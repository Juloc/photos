namespace Photos.Sources;

/// <summary>A stream over an opened file of a drive whose every piece is read through the gate; it closes the file.</summary>
public sealed class GatedStream(SourceGate gate, ISourceFile file, long length) : Stream
{
    private long _read;
    private int _closed;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => length;
    public override long Position { get => _read; set => throw new NotSupportedException(); }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var want = (int)Math.Min(Math.Min(buffer.Length, 256 * 1024), length - _read);
        if (want <= 0) return 0;
        // into a piece of its own: a read that hangs and comes back later must not write into a buffer that is in use again
        var (piece, n) = await gate.RunAsync(() => { var own = new byte[want]; return (own, file.Read(own, want)); }, cancellationToken);
        piece.AsSpan(0, n).CopyTo(buffer.Span);
        _read += n;
        return n;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("A file of a source is read with ReadAsync.");
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Flush() { }

    public override async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0) await gate.CloseAsync(file);
        await base.DisposeAsync();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _closed, 1) == 0) _ = gate.CloseAsync(file).AsTask();
        base.Dispose(disposing);
    }
}
