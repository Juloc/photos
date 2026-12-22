using Base.Web;

namespace Photos.Sources;

/// <summary>
/// The job "source": one part of a read of a folder (<see cref="SourceReader"/>). Queued only by a person who presses "read now" (and by itself for the next part). The worker runs one job at a time, and each part queues the next one behind
/// what waits already, so a long read is work of low priority. A fault of the drive is a state of the source, never a retry; a fault of the app is tried again, then the source says it failed.
/// </summary>
public sealed class SourceReadHandler(SourceReader reader) : IJobHandler
{
    public string Kind => SourceWrites.JobKind;

    public int MaxTries => 3;

    public async Task RunAsync(JobContext job, CancellationToken ct)
    {
        if (job.PayloadAs<SourceJob>() is not { } part) return;
        try { await reader.RunAsync(part, ct); }
        catch (Exception e) when (e is not OperationCanceledException && job.Tries >= MaxTries)
        {
            await reader.EndAsync(part.Source, part.Generation, "failed", ct);
            throw;
        }
    }
}
