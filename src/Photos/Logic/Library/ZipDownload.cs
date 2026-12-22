using System.IO.Compression;
using System.IO.Pipelines;
using System.Text;
using Base.Data;
using Microsoft.Extensions.Logging;
using Npgsql;
using Photos.Albums;
using Photos.Sources;

namespace Photos.Library;

/// <param name="Person">Whose pictures they are read as.</param><param name="Album">The album the pictures must still be in, or null for chosen pictures.</param>
/// <param name="Assets">The pictures, in order.</param><param name="NoteName">The name of the text file that lists what could not be read.</param><param name="NoteIntro">Its first line.</param>
public sealed record ZipRequest(Guid Person, Guid? Album, Guid[] Assets, string NoteName, string NoteIntro);

/// <summary>
/// Makes a zip while it is sent: nothing is held whole in memory or written to disk (a pipe of a few pieces lies between the maker and the answer). Every picture is asked of the access view again at the moment it is written, so one that went to
/// the bin, was hidden or left the album meanwhile is left out. A picture of a folder whose drive does not answer is left out and named in a text file in the zip. The originals go in as they are, uncompressed.
/// </summary>
public sealed class ZipDownload(NpgsqlDataSource db, Inbox inbox, OriginalsTree tree, SourceAccess access, ILogger<ZipDownload> log)
{
    private const string StillInAlbum = $"""
        select 1 from albums al join album_items ai on ai.album = al.id join visible_assets($1) v on v.item_id = ai.item
        where al.id = $3 and v.asset_id = $2 and {AlbumWrites.Seen} limit 1
        """;

    /// <summary>The stream of the answer; the zip is made only as far as it is read, and stops when it is closed.</summary>
    public Stream Open(ZipRequest request) => new MadeWhileRead((writer, ct) => WriteAsync(request, writer, ct), log);

    private async Task WriteAsync(ZipRequest request, Stream to, CancellationToken ct)
    {
        var names = new ZipNames();
        names.Take(request.NoteName, "note.txt");
        var notes = new List<string>();
        await using var zip = await ZipArchive.CreateAsync(to, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8, ct);
        foreach (var asset in request.Assets)
        {
            ct.ThrowIfCancellationRequested();
            if (request.Album is { } album && (await db.QueryAsync(StillInAlbum, static r => true, ct, request.Person, asset, album)).Count == 0) continue;
            if (await OpenAsync(request.Person, asset, ct) is not var (photo, original)) continue;
            if (original.Moved && await OpenAsync(request.Person, asset, ct) is var (again, after)) (photo, original) = (again, after);       // it went into the tree just now
            var name = photo.FileName.Length > 0 ? photo.FileName : Path.GetFileName(photo.Path) ?? "";
            var entryName = names.Take(name, asset.ToString("N"));
            if (original.Content is not { } content) { notes.Add(entryName); continue; }
            await using (content)
            {
                var entry = zip.CreateEntry(entryName, CompressionLevel.NoCompression);
                if (photo.ShownAt.Year is >= 1980 and <= 2107) entry.LastWriteTime = new DateTimeOffset(DateTime.SpecifyKind(photo.ShownAt, DateTimeKind.Unspecified), TimeSpan.Zero);
                await using var into = await entry.OpenAsync(ct);
                var buffer = new byte[64 * 1024];
                while (true)
                {
                    int n;
                    try { n = await content.ReadAsync(buffer, ct); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or SourceUnreachableException) { notes.Add(entryName + " (incomplete)"); break; }
                    if (n == 0) break;
                    await into.WriteAsync(buffer.AsMemory(0, n), ct);
                }
            }
        }
        if (notes.Count == 0) return;
        var note = zip.CreateEntry(request.NoteName);
        await using var text = await note.OpenAsync(ct);
        await text.WriteAsync(Encoding.UTF8.GetBytes(request.NoteIntro + "\n" + string.Join('\n', notes) + "\n"), ct);
    }

    private async Task<(OpenedPhoto Photo, Original Original)?> OpenAsync(Guid person, Guid asset, CancellationToken ct)
    {
        var found = await db.QueryAsync(PhotoAccess.Sql, PhotoAccess.Row, ct, person, asset);
        if (found.Count == 0) return null;
        var photo = found[0];
        if (photo.Path is null && !photo.InInbox) photo = photo with { Places = [.. await db.QueryAsync(PhotoAccess.PlacesSql, PhotoAccess.Place, ct, person, asset)] };
        return (photo, await Originals.OpenAsync(photo, inbox, tree, access, ct));
    }

    /// <summary>A read-only stream whose bytes a task writes while they are read; closing it stops the task.</summary>
    private sealed class MadeWhileRead(Func<Stream, CancellationToken, Task> make, ILogger log) : Stream
    {
        private readonly Pipe _pipe = new(new PipeOptions(pauseWriterThreshold: 256 * 1024, resumeWriterThreshold: 128 * 1024));
        private readonly CancellationTokenSource _stop = new();
        private Stream? _from;
        private Task? _making;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_from is null)
            {
                _from = _pipe.Reader.AsStream();
                _making = Task.Run(MakeAsync);
            }
            return _from.ReadAsync(buffer, cancellationToken);
        }

        private async Task MakeAsync()
        {
            try
            {
                await make(_pipe.Writer.AsStream(leaveOpen: true), _stop.Token);
                await _pipe.Writer.CompleteAsync();
            }
            catch (Exception e)
            {
                if (!_stop.IsCancellationRequested) log.LogError(e, "A zip download broke off");
                await _pipe.Writer.CompleteAsync(e);          // the reader gets the fault: a cut off download is never a whole zip
            }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("A zip download is read with ReadAsync.");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }

        public override async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _pipe.Reader.CompleteAsync();          // lets a writer that waits for room go on, to see that it is stopped
            if (_making is { } making) await making;
            _stop.Dispose();
            await base.DisposeAsync();
        }
    }
}
