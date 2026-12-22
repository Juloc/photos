using System.Security.Cryptography;
using Base.Data;
using Base.Service;
using Base.Web;
using Base.Web.Files;
using Base.Web.Images;
using Microsoft.Extensions.Logging;
using Npgsql;
using Photos.Albums;
using Photos.Library;
using Photos.Sources;

namespace Photos.Import;

/// <summary>A zip of a source read at any place through the sources' gate.</summary>
internal sealed class SourceRandomRead(SourceAccess access, ISourceFile file, long length) : IRandomRead
{
    public long Length => length;

    public ValueTask<int> ReadAsync(byte[] buffer, int count, long position, CancellationToken ct) => access.ReadAtAsync(file, buffer, count, position, ct);
}

/// <summary>
/// The move from Google (ARCHITECTURE "Import from Google Takeout"), one part at a time as the job "google" runs it, so a restart goes on where it was: <c>list</c> the entries of every zip, <c>read</c> the JSON files, <c>pair</c> them with their
/// pictures, <c>take</c> the pictures one by one (unpacked into one temporary file, then the way of an upload), make the <c>albums</c>, count. Nothing below the sources root is written; no name of a zip is ever used as a path.
/// </summary>
public sealed class GoogleImporter(NpgsqlDataSource db, SourceAccess access, DerivedCache cache, Inbox inbox, InboxKeeper keeper, Jobs jobs, JobRuns runs, Zones zones, TimeProvider clock, ILogger<GoogleImporter> log)
{
    public const string JobKind = "google", RunKind = "photos.google";
    public const int MaxZips = 500, MaxEntries = 500_000;

    private static readonly TimeSpan Lot = TimeSpan.FromSeconds(20), LongestPause = TimeSpan.FromHours(1);

    private sealed record Import(Guid Person, string Folder, string Phase, int Generation, long Run, int Waits, TimeZoneInfo Zone);

    /// <summary>The move cannot go on; the code says why.</summary>
    private sealed class Stop(string problem) : Exception(problem)
    {
        public string Problem => Message;
    }

    /// <summary>The pause of the move: the drive does not answer, or the inbox has no room.</summary>
    private sealed class Pause(string problem) : Exception(problem)
    {
        public string Problem => Message;
    }

    public async Task RunAsync(ImportJob job, CancellationToken ct)
    {
        var rows = await db.QueryAsync($$"""
            select i.folder, i.phase, i.run_id, i.waits,
                   (select value #>> '{}' from user_settings where user_id = i.person and key = '{{Zones.Key}}'),
                   (select value #>> '{}' from user_settings where user_id = i.person and key = '{{Zones.DeviceKey}}')
            from imports i where i.person = $1 and i.generation = $2 and i.state in ('running', 'waiting')
            """,
            r => new Import(job.Person, r.GetString(0), r.GetString(1), job.Generation, r.IsDBNull(2) ? 0 : r.GetInt64(2), r.GetInt32(3),
                zones.Known(r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5)) ?? zones.Default), ct, job.Person, job.Generation);
        if (rows.Count == 0) return;                            // ended or started anew meanwhile
        var import = rows[0];
        try
        {
            await db.ExecAsync("update imports set state = 'running', problem = null where person = $1 and generation = $2 and state = 'waiting'", ct, import.Person, import.Generation);
            var done = import.Phase switch
            {
                "list" => await ListAsync(import, ct),
                "read" => await ReadSidecarsAsync(import, ct),
                "pair" => await PairAsync(import, ct),
                "take" => await TakeAsync(import, ct),
                _ => await FinishAsync(import, ct),
            };
            if (!done) await NextAsync(import, job, null, ct);
        }
        catch (Stop stop) { await FailAsync(import.Person, import.Generation, stop.Problem, ct); }
        catch (Pause pause) { await WaitAsync(import, job, pause.Problem, ct); }
        catch (Exception e) when (e is SourceUnreachableException or IOException) { await WaitAsync(import, job, "unreachable", ct); }
    }

    private async Task NextAsync(Import import, ImportJob job, DateTimeOffset? after, CancellationToken ct)
    {
        await using var tx = await SqlTx.BeginAsync(db, ct);
        if (!await StillAsync(tx, import, ct)) return;
        if (after is null) await tx.ExecAsync("update imports set waits = 0 where person = $1", ct, import.Person);
        var next = job with { Part = job.Part + 1 };
        await jobs.QueueAsync(tx, JobKind, $"{next.Person:N}:{next.Generation}:{next.Part}", next, after, ct);
        await tx.CommitAsync(ct);
    }

    private async Task WaitAsync(Import import, ImportJob job, string problem, CancellationToken ct)
    {
        var pause = TimeSpan.FromMinutes(1 << Math.Min(import.Waits, 6));
        if (pause > LongestPause) pause = LongestPause;
        await db.ExecAsync("update imports set state = 'waiting', problem = $3, waits = waits + 1 where person = $1 and generation = $2 and state = 'running'", ct, import.Person, import.Generation, problem);
        if (problem == "room") await WakeInboxAsync(ct);
        await NextAsync(import, job, clock.GetUtcNow() + pause, ct);
    }

    private async Task WakeInboxAsync(CancellationToken ct)
    {
        await using var tx = await SqlTx.BeginAsync(db, ct);
        await jobs.QueueAsync(tx, InboxMover.JobKind, "google-" + Guid.CreateVersion7(), null, null, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Ends a move that cannot go on.</summary>
    public async Task FailAsync(Guid person, int generation, string problem, CancellationToken ct)
    {
        var rows = await db.QueryAsync("update imports set state = 'failed', problem = $3, ended = $4 where person = $1 and generation = $2 and state in ('running', 'waiting') returning run_id",
            static r => r.IsDBNull(0) ? 0 : r.GetInt64(0), ct, person, generation, problem, clock.GetUtcNow());
        if (rows.Count > 0) await runs.EndAsync(rows[0], "google_" + problem, ct);
    }

    private static async Task<bool> StillAsync(SqlTx tx, Import import, CancellationToken ct) =>
        (await tx.QueryAsync("select 1 from imports where person = $1 and generation = $2 and state in ('running', 'waiting') for no key update", static r => true, ct, import.Person, import.Generation)).Count == 1;

    private async Task PhaseAsync(Import import, string phase, string? stepDone, string step, CancellationToken ct)
    {
        if (await db.ExecAsync("update imports set phase = $3 where person = $1 and generation = $2", ct, import.Person, import.Generation, phase) == 0) return;
        if (stepDone is not null) await runs.StepAsync(import.Run, stepDone, "done", ct);
        await runs.StepAsync(import.Run, step, "running", ct);
    }

    // ---- the zips and their entries ----

    private async Task<bool> ListAsync(Import import, CancellationToken ct)
    {
        var listed = await db.QueryAsync("select count(*) from import_zips where person = $1", static r => r.GetInt64(0), ct, import.Person);
        if (listed[0] == 0)
        {
            await runs.StepAsync(import.Run, "zips", "running", ct);
            var zips = await access.ZipsAsync(import.Folder, MaxZips, ct) ?? throw new Pause("unreachable");
            if (zips.Count == 0) throw new Stop("no_zips");
            await db.ExecAsync("insert into import_zips (person, name, bytes, modified) select $1, t.name, t.bytes, t.modified from unnest($2::text[], $3::bigint[], $4::bigint[]) as t(name, bytes, modified) on conflict do nothing", ct,
                import.Person, zips.Select(z => z.Name).ToArray(), zips.Select(z => z.Bytes).ToArray(), zips.Select(z => z.Modified).ToArray());
        }
        var started = clock.GetTimestamp();
        while (clock.GetElapsedTime(started) < Lot)
        {
            var next = await db.QueryAsync("select name, bytes, modified from import_zips where person = $1 and state = 'new' order by name limit 1",
                static r => (Name: r.GetString(0), Bytes: r.GetInt64(1), Modified: r.GetInt64(2)), ct, import.Person);
            if (next.Count == 0)
            {
                // of an export of several products only Google Photos is taken
                var folders = await db.QueryAsync("select distinct folder from import_entries where person = $1", static r => r.GetString(0), ct, import.Person);
                if (folders.Any(TakeoutNames.InGooglePhotos))
                    await db.ExecAsync("delete from import_entries where person = $1 and folder = any($2)", ct, import.Person, folders.Where(f => !TakeoutNames.InGooglePhotos(f)).ToArray());
                await PhaseAsync(import, "read", "zips", "facts", ct);
                return false;
            }
            await ListZipAsync(import, next[0].Name, next[0].Bytes, next[0].Modified, ct);
        }
        return false;
    }

    /// <summary>Opens a zip of the export; it must still be the file that was listed.</summary>
    private async Task<(ISourceFile File, SourceRandomRead Read)> OpenZipAsync(Import import, string name, long bytes, long modified, CancellationToken ct)
    {
        var opened = await access.OpenAsync(import.Folder, name, ct);
        if (opened.State == OpenState.Unreachable) throw new SourceUnreachableException();
        if (opened.State != OpenState.Ok) throw new Stop("changed");
        if (opened.Bytes != bytes || opened.Modified != modified)
        {
            await access.CloseAsync(opened.File!);
            throw new Stop("changed");
        }
        return (opened.File!, new SourceRandomRead(access, opened.File!, opened.Bytes));
    }

    private async Task ListZipAsync(Import import, string zip, long bytes, long modified, CancellationToken ct)
    {
        var (file, read) = await OpenZipAsync(import, zip, bytes, modified, ct);
        ZipReader.Directory directory;
        try { directory = await ZipReader.ReadDirectoryAsync(read, ct); }
        catch (ZipDataException e)
        {
            log.LogWarning("A zip of an export cannot be read: {Problem}", e.Message);
            await db.ExecAsync("update import_zips set state = 'broken' where person = $1 and name = $2", ct, import.Person, zip);
            return;
        }
        catch (IOException) { throw new SourceUnreachableException(); }
        finally { await access.CloseAsync(file); }

        var entries = new List<(int N, string Folder, string Name, string Kind, string Ending, ZipItem Item)>();
        for (var n = 0; n < directory.Items.Count; n++)
        {
            var item = directory.Items[n];
            var path = item.Name;
            // names are never used as paths; one that tries to be one is not an export's
            if (path.Length == 0 || path.EndsWith('/') || path.StartsWith('/') || path.Any(char.IsControl) || path.Split('/').Any(part => part is "." or "..")) continue;
            var slash = path.LastIndexOf('/');
            var (folder, name) = slash < 0 ? ("", path) : (path[..slash], path[(slash + 1)..]);
            if (name.StartsWith('.') || folder.StartsWith("__MACOSX", StringComparison.Ordinal)) continue;
            var ending = SourcePaths.Ending(name);
            var kind = name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? "json"
                : SourcePaths.IsPictureName(name) ? "picture"
                : ending is "html" or "htm" or "txt" or "csv" ? null : "unsupported";
            if (kind is not null) entries.Add((n, folder, name, kind, kind == "unsupported" ? (ending.Length > 0 ? ending : "?") : "", item));
        }

        await using var tx = await SqlTx.BeginAsync(db, ct);
        if (!await StillAsync(tx, import, ct)) return;
        var total = await tx.QueryAsync("select count(*) from import_entries where person = $1", static r => r.GetInt64(0), ct, import.Person);
        if (total[0] + entries.Count > MaxEntries) throw new Stop("too_big");
        foreach (var lot in entries.Chunk(5000))
            await tx.ExecAsync("""
                insert into import_entries (person, zip, n, folder, name, kind, ending, size, packed, crc, method, header_at, readable)
                select $1, $2, t.* from unnest($3::int[], $4::text[], $5::text[], $6::text[], $7::text[], $8::bigint[], $9::bigint[], $10::bigint[], $11::int[], $12::bigint[], $13::boolean[])
                    as t(n, folder, name, kind, ending, size, packed, crc, method, header_at, readable)
                on conflict do nothing
                """, ct, import.Person, zip,
                lot.Select(e => e.N).ToArray(), lot.Select(e => e.Folder).ToArray(), lot.Select(e => e.Name).ToArray(), lot.Select(e => e.Kind).ToArray(), lot.Select(e => e.Ending).ToArray(),
                lot.Select(e => e.Item.Size).ToArray(), lot.Select(e => e.Item.Compressed).ToArray(), lot.Select(e => (long)e.Item.Crc).ToArray(), lot.Select(e => e.Item.Method).ToArray(),
                lot.Select(e => e.Item.HeaderAt).ToArray(), lot.Select(e => e.Item.Readable).ToArray());
        await tx.ExecAsync("update import_zips set state = 'listed' where person = $1 and name = $2", ct, import.Person, zip);
        await tx.CommitAsync(ct);
    }

    private sealed record Entry(string Zip, int N, string Folder, string Name, ZipItem Item, string? JsonZip, int? JsonN);

    private const string EntryColumns = "e.zip, e.n, e.folder, e.name, e.size, e.packed, e.crc, e.method, e.header_at, e.readable, e.json_zip, e.json_n";

    private static Entry ReadEntry(NpgsqlDataReader r) => new(r.GetString(0), r.GetInt32(1), r.GetString(2), r.GetString(3),
        new ZipItem(r.GetString(3), r.GetInt64(5), r.GetInt64(4), (uint)r.GetInt64(6), r.GetInt32(7), r.GetInt64(8), r.GetBoolean(9)),
        r.IsDBNull(10) ? null : r.GetString(10), r.IsDBNull(11) ? null : r.GetInt32(11));

    /// <summary>The one zip that is open while a part runs.</summary>
    private sealed class OpenZips(GoogleImporter importer, Import import) : IAsyncDisposable
    {
        private string? _name;
        private ISourceFile? _file;
        private SourceRandomRead? _read;

        public async Task<IRandomRead> GetAsync(string name, CancellationToken ct)
        {
            if (name == _name) return _read!;
            await DisposeAsync();
            var row = (await importer.Db.QueryAsync("select bytes, modified from import_zips where person = $1 and name = $2", static r => (r.GetInt64(0), r.GetInt64(1)), ct, import.Person, name)).Single();
            (_file, _read) = await importer.OpenZipAsync(import, name, row.Item1, row.Item2, ct);
            _name = name;
            return _read;
        }

        public async ValueTask DisposeAsync()
        {
            if (_file is { } file) await importer.Access.CloseAsync(file);
            (_name, _file, _read) = (null, null, null);
        }
    }

    private NpgsqlDataSource Db => db;
    private SourceAccess Access => access;

    // ---- the JSON files ----

    private async Task<bool> ReadSidecarsAsync(Import import, CancellationToken ct)
    {
        var todo = await db.QueryAsync($"select {EntryColumns} from import_entries e where e.person = $1 and e.kind = 'json' and e.state = 'new' order by e.zip, e.header_at limit 1000", ReadEntry, ct, import.Person);
        if (todo.Count == 0)
        {
            await PhaseAsync(import, "pair", null, "facts", ct);
            return false;
        }
        await using var zips = new OpenZips(this, import);
        var started = clock.GetTimestamp();
        using var content = new MemoryStream();
        foreach (var entry in todo)
        {
            if (clock.GetElapsedTime(started) > Lot) break;
            var zip = await zips.GetAsync(entry.Zip, ct);
            TakeoutFacts? facts = null;
            content.SetLength(0);
            try
            {
                await ZipReader.CopyAsync(zip, entry.Item, content, TakeoutJson.MaxBytes, null, ct);
                facts = TakeoutJson.Read(content.ToArray());
            }
            catch (ZipDataException) { /* a JSON that cannot be read is no JSON; its picture counts as without one */ }
            catch (IOException) { throw new SourceUnreachableException(); }
            await db.ExecAsync("""
                update import_entries set state = $4, title = $5, description = $6, taken = $7, lat = $8, lon = $9, favourite = $10, trashed = $11, album = $12
                where person = $1 and zip = $2 and n = $3
                """, ct, import.Person, entry.Zip, entry.N, facts is null ? "failed" : "present", facts?.Title, facts?.Description, facts?.Taken, facts?.Latitude, facts?.Longitude,
                facts?.Favourite ?? false, facts?.Trashed ?? false, facts?.Album ?? false);
        }
        return false;
    }

    private async Task<bool> PairAsync(Import import, CancellationToken ct)
    {
        var folders = await db.QueryAsync("select distinct folder from import_entries where person = $1 and kind = 'picture' order by folder", static r => r.GetString(0), ct, import.Person);
        foreach (var folder in folders)
        {
            var pictures = await db.QueryAsync("select distinct name from import_entries where person = $1 and folder = $2 and kind = 'picture'", static r => r.GetString(0), ct, import.Person, folder);
            var jsons = (await db.QueryAsync("select name, title, zip, n, album from import_entries where person = $1 and folder = $2 and kind = 'json' and state = 'present' order by zip, n",
                static r => (Name: r.GetString(0), Title: r.IsDBNull(1) ? null : r.GetString(1), Zip: r.GetString(2), N: r.GetInt32(3), Album: r.GetBoolean(4)), ct, import.Person, folder))
                .Where(j => !j.Album && !TakeoutNames.IsAlbumFile(j.Name)).DistinctBy(j => j.Name).ToDictionary(j => j.Name, StringComparer.Ordinal);
            var pairs = TakeoutNames.Pair(pictures, [.. jsons.Values.Select(j => new Sidecar(j.Name, j.Title))]);
            if (pairs.Count == 0) continue;
            var found = pairs.Select(p => (Picture: p.Key, Json: jsons[p.Value])).ToList();
            await db.ExecAsync("""
                update import_entries e set json_zip = t.zip, json_n = t.n from unnest($3::text[], $4::text[], $5::int[]) as t(name, zip, n)
                where e.person = $1 and e.folder = $2 and e.kind = 'picture' and e.name = t.name
                """, ct, import.Person, folder, found.Select(f => f.Picture).ToArray(), found.Select(f => f.Json.Zip).ToArray(), found.Select(f => f.Json.N).ToArray());
        }
        await PhaseAsync(import, "take", "facts", "take", ct);
        return false;
    }

    // ---- the pictures ----

    private async Task<bool> TakeAsync(Import import, CancellationToken ct)
    {
        // those with a JSON first: the copy that says more makes the row
        var todo = await db.QueryAsync($"select {EntryColumns} from import_entries e where e.person = $1 and e.kind = 'picture' and e.state = 'new' order by (e.json_zip is null), e.zip, e.header_at limit 200", ReadEntry, ct, import.Person);
        if (todo.Count == 0)
        {
            await PhaseAsync(import, "albums", "take", "albums", ct);
            return false;
        }
        var settings = (await db.QueryAsync("select (select value::text from instance_settings where key = $1), (select value::text from instance_settings where key = $2)",
            static r => (Max: r.IsDBNull(0) ? null : r.GetString(0), Inbox: r.IsDBNull(1) ? null : r.GetString(1)), ct, PhotoLimits.MaxMbKey, PhotoLimits.InboxGbKey))[0];
        var (max, limit) = (PhotoLimits.MaxBytes(settings.Max), PhotoLimits.InboxBytes(settings.Inbox));
        inbox.Ensure();
        await using var zips = new OpenZips(this, import);
        var started = clock.GetTimestamp();
        var done = 0;
        foreach (var entry in todo)
        {
            if (clock.GetElapsedTime(started) > Lot) break;
            var seen = await db.QueryAsync("select asset from import_seen where person = $1 and folder = $2 and name = $3 and size = $4 and crc = $5", static r => r.GetGuid(0), ct,
                import.Person, entry.Folder, entry.Name, entry.Item.Size, (long)entry.Item.Crc);
            if (seen.Count > 0) { await MarkAsync(import, entry, "present", seen[0], ct); continue; }
            var sidecar = entry.JsonZip is null ? null : await SidecarAsync(import, entry.JsonZip, entry.JsonN!.Value, ct);
            if (sidecar?.Trashed == true) { await MarkAsync(import, entry, "skipped", null, ct); continue; }
            if (!entry.Item.Readable || entry.Item.Size == 0 || entry.Item.Size > max) { await MarkAsync(import, entry, "failed", null, ct); continue; }
            InboxKeeper.Room room;
            await using (var tx = await SqlTx.BeginAsync(db, ct))
            {
                room = await keeper.MakeRoomAsync(tx, entry.Item.Size, limit, ct);
                await tx.CommitAsync(ct);
            }
            keeper.Delete(room);
            if (room.Bytes < entry.Item.Size) throw new Pause("room");
            await TakeOneAsync(import, entry, sidecar, await zips.GetAsync(entry.Zip, ct), max, ct);
            if (++done % 20 == 0) await ProgressAsync(import, ct);
        }
        await ProgressAsync(import, ct);
        return false;
    }

    private Task MarkAsync(Import import, Entry entry, string state, Guid? asset, CancellationToken ct) =>
        db.ExecAsync("update import_entries set state = $4, asset = $5 where person = $1 and zip = $2 and n = $3", ct, import.Person, entry.Zip, entry.N, state, asset);

    private sealed record Saved(string? Description, DateTimeOffset? Taken, double? Latitude, double? Longitude, bool Favourite, bool Trashed);

    private async Task<Saved?> SidecarAsync(Import import, string zip, int n, CancellationToken ct) =>
        (await db.QueryAsync("select description, taken, lat, lon, favourite, trashed from import_entries where person = $1 and zip = $2 and n = $3",
            static r => new Saved(r.IsDBNull(0) ? null : r.GetString(0), r.IsDBNull(1) ? null : r.GetFieldValue<DateTimeOffset>(1), r.IsDBNull(2) ? null : r.GetDouble(2), r.IsDBNull(3) ? null : r.GetDouble(3),
                r.GetBoolean(4), r.GetBoolean(5)), ct, import.Person, zip, n)).FirstOrDefault();

    private async Task ProgressAsync(Import import, CancellationToken ct)
    {
        var (done, total) = (await db.QueryAsync("select count(*) filter (where state <> 'new'), count(*) from import_entries where person = $1 and kind = 'picture'",
            static r => (r.GetInt64(0), r.GetInt64(1)), ct, import.Person))[0];
        await runs.ProgressAsync(import.Run, "take", done, total, null, ct);
    }

    /// <summary>One picture: out of the zip into one temporary file, checked as an upload is, then the way of an upload (inbox, small pictures), the day and place of its JSON with it.</summary>
    private async Task TakeOneAsync(Import import, Entry entry, Saved? sidecar, IRandomRead zip, long max, CancellationToken ct)
    {
        var tmp = Path.Combine(inbox.TmpDir, Guid.NewGuid().ToString("N") + ".google");
        try
        {
            byte[] sha;
            var head = new byte[FileKinds.HeadBytes];
            var have = 0;
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            await using (var to = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
            {
                try
                {
                    await ZipReader.CopyAsync(zip, entry.Item, to, max, piece =>
                    {
                        hash.AppendData(piece.Span);
                        var more = Math.Min(head.Length - have, piece.Length);
                        piece.Span[..more].CopyTo(head.AsSpan(have));
                        have += more;
                    }, ct);
                }
                catch (ZipDataException) { await MarkAsync(import, entry, "failed", null, ct); return; }
                to.Flush(flushToDisk: true);
                sha = hash.GetHashAndReset();
            }
            var type = FileKinds.Sniff(head.AsSpan(0, have));
            var facts = FileKinds.IsImage(type) ? ImageFacts.Read(tmp) : ImageFacts.Empty;
            if (facts.Width is not { } width || facts.Height is not { } height) { await MarkAsync(import, entry, "failed", null, ct); return; }

            var said = sidecar?.Taken is { } taken ? DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(taken, import.Zone).DateTime, DateTimeKind.Unspecified) : (DateTime?)null;
            var caption = sidecar?.Description is { } text ? text.Length > AlbumLimits.MaxCaption ? text[..(char.IsHighSurrogate(text[AlbumLimits.MaxCaption - 1]) ? AlbumLimits.MaxCaption - 1 : AlbumLimits.MaxCaption)] : text : "";
            var own = facts.Latitude is not null && facts.Longitude is not null;       // the place in the picture itself wins
            var added = new ImportFacts(said, own ? null : sidecar?.Latitude, own ? null : sidecar?.Longitude, caption, sidecar?.Favourite ?? false);
            var draft = new PhotoDraft(tmp, sha, entry.Item.Size, type, width, height, facts.Orientation, facts.TakenLocal, facts.Offset, facts.Latitude, facts.Longitude,
                PhotoIntake.Camera(facts.Make, facts.Model), facts.Lens, FileNames.Clean(entry.Name))
            { Derived = await cache.MakeAsync(sha, tmp, null, null, ct) is null };

            await using var tx = await SqlTx.BeginAsync(db, ct);
            if (!await StillAsync(tx, import, ct)) return;
            var stored = await PhotoWrites.SaveAsync(tx, import.Person, draft, import.Zone, inbox, jobs, clock, ct, added);
            await tx.ExecAsync("update import_entries set state = $4, asset = $5 where person = $1 and zip = $2 and n = $3", ct,
                import.Person, entry.Zip, entry.N, stored.Duplicate ? "present" : "added", stored.Asset);
            await tx.ExecAsync("insert into import_seen (person, folder, name, size, crc, asset) values ($1, $2, $3, $4, $5, $6) on conflict do nothing", ct,
                import.Person, entry.Folder, entry.Name, entry.Item.Size, (long)entry.Item.Crc, stored.Asset);
            if (!stored.Duplicate && draft.Derived && draft.Camera is { } camera && (OriginalPaths.IsDay(draft.TakenLocal) ? draft.TakenLocal : added.Taken) is { } when)
                await DuplicatesAsync(tx, import.Person, stored.Asset, sha, camera, when, ct);
            await tx.CommitAsync(ct);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    /// <summary>Records pictures of the person that are likely this one in another quality: the same second, the same camera, other bytes, alike when shrunk to 8 x 8. Nothing is merged or removed.</summary>
    private async Task DuplicatesAsync(SqlTx tx, Guid person, Guid asset, byte[] sha, string camera, DateTime taken, CancellationToken ct)
    {
        var others = await tx.QueryAsync("""
            select a.id, a.sha256 from library_items li join assets a on a.id = li.asset
            where li.person = $1 and a.id <> $2 and a.camera = $3 and date_trunc('second', coalesce(a.taken_local, li.import_taken)) = date_trunc('second', $4::timestamp) limit 20
            """, static r => (Asset: r.GetGuid(0), Sha: r.GetFieldValue<byte[]>(1)), ct, person, asset, camera, DateTime.SpecifyKind(taken, DateTimeKind.Unspecified));
        if (others.Count == 0 || SmallPicture.Grey(cache.PathOf(sha, DerivedCache.Tile)) is not { } mine) return;
        foreach (var other in others)
            if (SmallPicture.Grey(cache.PathOf(other.Sha, DerivedCache.Tile)) is { } theirs && SmallPicture.LookAlike(mine, theirs))
                await tx.ExecAsync("insert into duplicate_pairs (person, a, b) values ($1, least($2::uuid, $3::uuid), greatest($2::uuid, $3::uuid)) on conflict do nothing", ct, person, asset, other.Asset);
    }

    // ---- albums and the numbers ----

    private async Task<bool> FinishAsync(Import import, CancellationToken ct)
    {
        var albums = await AlbumsAsync(import, ct);
        const string Got = "kind = 'picture' and state in ('added', 'present') and asset is not null";
        var numbers = (await db.QueryAsync($"""
            select (select count(distinct asset) from import_entries where person = $1 and kind = 'picture' and state = 'added')::int,
                   (select count(distinct e.asset) from import_entries e where e.person = $1 and e.kind = 'picture' and e.state = 'present'
                      and not exists (select 1 from import_entries n where n.person = $1 and n.asset = e.asset and n.state = 'added'))::int,
                   (select count(distinct e.asset) from import_entries e where e.person = $1 and {Got}
                      and not exists (select 1 from import_entries j where j.person = $1 and j.asset = e.asset and j.json_zip is not null))::int,
                   ((select count(*) from (select distinct name, size, crc from import_entries where person = $1 and kind = 'picture' and state = 'failed') f)
                      + (select count(*) from import_zips where person = $1 and state = 'broken'))::int
            """, static r => (Added: r.GetInt32(0), Present: r.GetInt32(1), WithoutJson: r.GetInt32(2), Failed: r.GetInt32(3)), ct, import.Person))[0];
        var endings = await db.QueryAsync("select ending, count(*)::int from (select distinct ending, name, size, crc from import_entries where person = $1 and kind = 'unsupported') u group by ending order by 2 desc, 1",
            static r => (Ending: r.GetString(0), Count: r.GetInt32(1)), ct, import.Person);
        var kinds = string.Join(",", endings.Take(8).Select(e => $"{e.Ending}:{e.Count}"));

        await using (var tx = await SqlTx.BeginAsync(db, ct))
        {
            if (!await StillAsync(tx, import, ct)) return true;
            await tx.ExecAsync("""
                update imports set state = 'done', problem = null, ended = $2, added = $3, present = $4, albums = $5, without_json = $6, failed = $7, unsupported = $8, unsupported_kinds = $9 where person = $1
                """, ct, import.Person, clock.GetUtcNow(), numbers.Added, numbers.Present, albums, numbers.WithoutJson, numbers.Failed, endings.Sum(e => e.Count), kinds);
            // the working list is done; what could not be read stays to be named
            await tx.ExecAsync("delete from import_entries where person = $1 and not (kind = 'picture' and state = 'failed')", ct, import.Person);
            await jobs.QueueAsync(tx, InboxMover.JobKind, "google-" + Guid.CreateVersion7(), null, null, ct);
            await tx.CommitAsync(ct);
        }
        await runs.StepAsync(import.Run, "albums", "done", ct);
        await runs.EndAsync(import.Run, "ok", ct);
        return true;
    }

    /// <summary>A folder with a file of its own facts is an album of that title; Google's groups by year are none. Returns how many folders of this run are albums.</summary>
    private async Task<int> AlbumsAsync(Import import, CancellationToken ct)
    {
        var found = (await db.QueryAsync("select folder, name, title, album from import_entries where person = $1 and kind = 'json' and state = 'present' and title is not null order by folder, zip, n",
                static r => (Folder: r.GetString(0), Name: r.GetString(1), Title: r.GetString(2), Album: r.GetBoolean(3)), ct, import.Person))
            .Where(j => (j.Album || TakeoutNames.IsAlbumFile(j.Name)) && !TakeoutNames.IsYearFolder(j.Folder)).DistinctBy(j => j.Folder).ToList();
        var albums = 0;
        foreach (var (folder, _, title, _) in found)
        {
            await using var tx = await SqlTx.BeginAsync(db, ct);
            if (!await StillAsync(tx, import, ct)) return albums;
            var pictures = await tx.QueryAsync("select distinct asset from import_entries where person = $1 and folder = $2 and kind = 'picture' and state in ('added', 'present') and asset is not null",
                static r => r.GetGuid(0), ct, import.Person, folder);
            if (pictures.Count == 0) continue;
            var made = await tx.QueryAsync("select i.album, a.id is not null from import_albums i left join albums a on a.id = i.album and a.owner = i.person where i.person = $1 and i.folder = $2",
                static r => (Album: r.GetGuid(0), There: r.GetBoolean(1)), ct, import.Person, folder);
            Guid album;
            if (made.Count == 0)
            {
                if ((await tx.QueryAsync("select count(*) from albums where owner = $1", static r => r.GetInt64(0), ct, import.Person))[0] >= AlbumLimits.MaxAlbums) continue;
                album = Guid.CreateVersion7();
                var name = string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (name.Length > AlbumLimits.MaxTitle) name = name[..(char.IsHighSurrogate(name[AlbumLimits.MaxTitle - 1]) ? AlbumLimits.MaxTitle - 1 : AlbumLimits.MaxTitle)];
                if (name.Length == 0) continue;
                await tx.ExecAsync("insert into albums (id, owner, title) values ($1, $2, $3)", ct, album, import.Person, name);
                await tx.ExecAsync("insert into import_albums (person, folder, album) values ($1, $2, $3)", ct, import.Person, folder, album);
            }
            else if (!made[0].There) continue;       // the person deleted it: it is not made again
            else album = made[0].Album;
            // only what was not put in before (what the person took out stays out), only the person's own pictures that are not in the bin, as far as the album takes them
            var fresh = await tx.QueryAsync("""
                select v.asset_id from visible_assets($1) v join library_items li on li.id = v.item_id and li.person = $1
                where v.asset_id = any($3) and not exists (select 1 from import_album_links l where l.person = $1 and l.folder = $2 and l.asset = v.asset_id)
                order by li.shown_at, li.id limit greatest(0, $4 - (select count(*) from album_items where album = $5))
                """, static r => r.GetGuid(0), ct, import.Person, folder, pictures.ToArray(), (long)AlbumLimits.MaxPerAlbum, album);
            foreach (var lot in fresh.Chunk(AlbumLimits.MaxPerCall))
                if (!(await AlbumWrites.AddAsync(tx, import.Person, album, lot, ct)).Ok) throw new InvalidOperationException("The pictures could not be put into the album.");
            await tx.ExecAsync("insert into import_album_links (person, folder, asset) select $1, $2, unnest($3::uuid[]) on conflict do nothing", ct, import.Person, folder, fresh.ToArray());
            await tx.CommitAsync(ct);
            albums++;
        }
        return albums;
    }
}
