using System.Collections.Concurrent;

namespace Photos.Sources;

/// <summary>The drive did not answer in time, or an earlier access to it still hangs.</summary>
public sealed class SourceUnreachableException() : Exception("The drive is not reachable.");

/// <summary>
/// The one gate every access to the sources root goes through (decision 4). A storage drive may be asleep, off or hanging, and a hung network mount cannot be cancelled: so each access runs apart, on a thread of its own, the caller waits at most
/// <see cref="Limit"/>, and while one access hangs no second one starts (the callers are told at once that the drive is not reachable). When the hung access comes back after all, what it opened is closed and the gate is free again.
/// Each access is small (a part of a folder's list, one open, one piece of a file), so a long read is many of them.
/// </summary>
public sealed class SourceGate(TimeSpan limit)
{
    public static readonly TimeSpan DefaultLimit = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly ConcurrentQueue<IDisposable> _toClose = new();
    private volatile bool _hung;

    public TimeSpan Limit => limit;

    /// <summary>An access ran past the limit and has not come back yet.</summary>
    public bool Hung => _hung;

    /// <summary>Runs one access. Throws <see cref="SourceUnreachableException"/> when it takes longer than the limit, or while another one hangs; a fault of the access itself (a file that is not there) is thrown as it is.</summary>
    public async Task<T> RunAsync<T>(Func<T> access, CancellationToken ct = default)
    {
        if (_hung || !await _one.WaitAsync(limit, ct)) throw new SourceUnreachableException();
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sync = new Lock();
        var abandoned = false;
        var thread = new Thread(() =>
        {
            T result = default!;
            Exception? fault = null;
            try { CloseLeftOvers(); result = access(); }
            catch (Exception e) { fault = e; }
            lock (sync)
            {
                if (!abandoned)
                {
                    if (fault is null) done.SetResult(result); else done.SetException(fault);
                    return;
                }
            }
            // nobody waits for this any more: close what it opened, then let the next access in
            Quietly(result as IDisposable);
            CloseLeftOvers();
            _hung = false;
            _one.Release();
        }) { IsBackground = true, Name = "source-access" };
        try { thread.Start(); }
        catch { _one.Release(); throw; }
        using (var timer = new CancellationTokenSource())
        {
            await Task.WhenAny(done.Task, Task.Delay(limit, timer.Token));
            await timer.CancelAsync();
        }
        lock (sync)
        {
            if (!done.Task.IsCompleted)
            {
                abandoned = true;
                _hung = true;          // the gate stays taken until the thread comes back
                throw new SourceUnreachableException();
            }
        }
        _one.Release();
        return await done.Task;
    }

    /// <summary>Closes a file or a folder list of the drive: through the gate, or, while it hangs, once it comes back. Never throws.</summary>
    public async ValueTask CloseAsync(IDisposable handle)
    {
        var started = false;
        try { await RunAsync(() => { started = true; handle.Dispose(); return true; }); }
        catch (Exception e) when (e is SourceUnreachableException or IOException or UnauthorizedAccessException)
        {
            if (!started) _toClose.Enqueue(handle);
        }
    }

    private void CloseLeftOvers()
    {
        while (_toClose.TryDequeue(out var handle)) Quietly(handle);
    }

    private static void Quietly(IDisposable? handle)
    {
        try { handle?.Dispose(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the drive is gone; there is nothing to do with a handle that was only read */ }
    }
}
