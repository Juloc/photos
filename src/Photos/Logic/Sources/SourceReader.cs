using System.Security.Cryptography;
using Base.Data;
using Base.Web;
using Base.Web.Files;
using Base.Web.Images;
using Base.Service;
using Microsoft.Extensions.Logging;
using Npgsql;
using Photos.Library;

namespace Photos.Sources;

/// <summary>
/// One part of a read of a source, as the job runs it: first the walk (what is there), then the new and changed files in small lots (so uploads and their small pictures get their turn, and a restart goes on where it was), then the end, which
/// is the only place where anything is marked as missing. Only files whose size or time changed are read; a file is taken through the gate into a copy in the data folder, from which its facts and small pictures are made as for an upload, and
/// that copy is removed at once. Nothing below the sources root is ever written, renamed or deleted.
/// </summary>
public sealed class SourceReader(NpgsqlDataSource db, SourceAccess access, SourceWalk walk, DerivedCache cache, Jobs jobs, JobRuns runs, TimeProvider clock, Zones zones, SourceTemp temp, ILogger<SourceReader> log)
{
    public const string LookStep = "look", ReadStep = "read";

    private static readonly TimeSpan Lot = TimeSpan.FromSeconds(20);
    private const int LotFiles = 200;

    private sealed record Source(Guid Id, Guid Person, string Folder, string Phase, int Generation, long Run, int Approved, TimeZoneInfo Zone);
    private sealed record Todo(string Path, long Bytes, long Modified);

    public async Task RunAsync(SourceJob job, CancellationToken ct)
    {
        // the zone of the person whose library the folder fills: a file's time is shown as their clock would say it
        var rows = await db.QueryAsync($$"""
            select s.person, s.folder, s.phase, s.run_id, s.approved_missing,
                   (select value #>> '{}' from user_settings where user_id = s.person and key = '{{Zones.Key}}'),
                   (select value #>> '{}' from user_settings where user_id = s.person and key = '{{Zones.DeviceKey}}')
            from sources s where s.id = $1 and s.generation = $2 and s.state = 'reading'
            """,
            r => new Source(job.Source, r.GetGuid(0), r.GetString(1), r.GetString(2), job.Generation, r.IsDBNull(3) ? 0 : r.GetInt64(3), r.GetInt32(4),
                zones.Known(r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6)) ?? zones.Default), ct, job.Source, job.Generation);
        if (rows.Count == 0) return;                            // removed, ended or read anew meanwhile
        var source = rows[0];
        try
        {
            if (source.Phase == "walk") await WalkAsync(source, job, ct);
            else if (await ReadLotAsync(source, ct)) await NextAsync(source, job, ct);
            else await FinishAsync(source, ct);
        }
        catch (SourceUnreachableException) { await EndAsync(source.Id, source.Generation, "unreachable", ct); }
    }

    /// <summary>Ends a read that cannot go on: the state says why, and nothing is marked as missing.</summary>
    public async Task EndAsync(Guid source, int generation, string state, CancellationToken ct)
    {
        var rows = await db.QueryAsync("update sources set state = $3, pending_missing = 0, approved_missing = 0 where id = $1 and generation = $2 and state = 'reading' returning run_id",
            static r => r.IsDBNull(0) ? 0 : r.GetInt64(0), ct, source, generation, state);
        if (rows.Count == 0) return;
        await db.ExecAsync("delete from source_found where source = $1", ct, source);
        await runs.EndAsync(rows[0], "source_" + state, ct);
    }

    private async Task WalkAsync(Source source, SourceJob job, CancellationToken ct)
    {
        await runs.StepAsync(source.Run, LookStep, "running", ct);
        var seen = await walk.WalkAsync(source.Folder, ct);
        if (seen.Fault is { } fault) { await EndAsync(source.Id, source.Generation, fault, ct); return; }

        await using (var tx = await SqlTx.BeginAsync(db, ct))
        {
            if (!await StillAsync(tx, source, ct)) return;
            await tx.ExecAsync("delete from source_found where source = $1", ct, source.Id);
            foreach (var lot in seen.Files.Chunk(5000))
                await tx.ExecAsync("insert into source_found (source, path, bytes, modified) select $1, t.path, t.bytes, t.modified from unnest($2::text[], $3::bigint[], $4::bigint[]) as t(path, bytes, modified) on conflict do nothing", ct,
                    source.Id, lot.Select(f => f.Path).ToArray(), lot.Select(f => f.Bytes).ToArray(), lot.Select(f => f.Modified).ToArray());
            // unchanged: the same path, size and time. A file that was marked as missing and is back is missing no more.
            await tx.ExecAsync("update source_found f set state = 'same' from asset_files a where f.source = $1 and a.source = $1 and a.path = f.path and a.bytes = f.bytes and a.modified = f.modified", ct, source.Id);
            await tx.ExecAsync("update asset_files a set missing_since = null from source_found f where a.source = $1 and f.source = $1 and f.path = a.path and f.bytes = a.bytes and f.modified = a.modified and a.missing_since is not null", ct, source.Id);
            // an unchanged picture without a day taken that still stands at the day it was added (read by an earlier version) moves to the time of its file
            await tx.ExecAsync("""
                update library_items li set shown_at = (to_timestamp((a.modified - 621355968000000000) / 10000000.0) at time zone $3), day_from_file = true
                from asset_files a join source_found f on f.source = a.source and f.path = a.path and f.bytes = a.bytes and f.modified = a.modified join assets s on s.id = a.asset
                where a.source = $1 and li.person = $2 and li.asset = a.asset and li.source = 'folder' and not li.day_from_file and s.taken_local is null and a.modified between $4 and $5
                """, ct, source.Id, source.Person, source.Zone.Id, FileTimes.OldestTicks, clock.GetUtcNow().AddDays(2).UtcTicks);
            var kinds = string.Join(",", seen.Unsupported.OrderByDescending(u => u.Value).ThenBy(u => u.Key, StringComparer.Ordinal).Take(8).Select(u => $"{u.Key}:{u.Value}"));
            await tx.ExecAsync("update sources set phase = 'read', unsupported = $2, unsupported_kinds = $3, skipped = $4, unlisted = $5, truncated = $6 where id = $1", ct,
                source.Id, seen.Unsupported.Values.Sum(), kinds, seen.Skipped, seen.Unlisted.ToArray(), seen.Truncated);
            await tx.CommitAsync(ct);
        }
        await AgainForLostCacheAsync(source, ct);
        await runs.StepAsync(source.Run, LookStep, "done", ct);
        await runs.StepAsync(source.Run, ReadStep, "running", ct);
        await ProgressAsync(source, ct);
        await NextAsync(source, job, ct);
    }

    /// <summary>An unchanged file whose small pictures are gone (a lost cache) is read again; this is the only way they come back for a picture of a folder.</summary>
    private async Task AgainForLostCacheAsync(Source source, CancellationToken ct)
    {
        var same = await db.QueryAsync("select f.path, s.sha256, s.derived_at is not null from source_found f join asset_files a on a.source = f.source and a.path = f.path and a.bytes = f.bytes and a.modified = f.modified join assets s on s.id = a.asset where f.source = $1 and f.state = 'same'",
            static r => (Path: r.GetString(0), Sha: r.GetFieldValue<byte[]>(1), Derived: r.GetBoolean(2)), ct, source.Id);
        var lost = same.Where(s => !s.Derived || !cache.Exists(s.Sha, DerivedCache.Tile) || !cache.Exists(s.Sha, DerivedCache.View)).Select(s => s.Path).ToArray();
        if (lost.Length > 0) await db.ExecAsync("update source_found set state = 'derive' where source = $1 and path = any($2)", ct, source.Id, lost);
    }

    private async Task NextAsync(Source source, SourceJob job, CancellationToken ct)
    {
        await using var tx = await SqlTx.BeginAsync(db, ct);
        if (!await StillAsync(tx, source, ct)) return;
        var next = job with { Part = job.Part + 1 };
        await jobs.QueueAsync(tx, SourceWrites.JobKind, $"{next.Source}:{next.Generation}:{next.Part}", next, null, ct);
        await tx.CommitAsync(ct);
    }

    private static async Task<bool> StillAsync(SqlTx tx, Source source, CancellationToken ct) =>
        (await tx.QueryAsync("select 1 from sources where id = $1 and generation = $2 and state = 'reading' for no key update", static r => true, ct, source.Id, source.Generation)).Count == 1;

    private async Task ProgressAsync(Source source, CancellationToken ct)
    {
        var (done, total) = (await db.QueryAsync("select count(*) filter (where state in ('done', 'failed')), count(*) filter (where state <> 'same') from source_found where source = $1",
            static r => (r.GetInt64(0), r.GetInt64(1)), ct, source.Id))[0];
        await runs.ProgressAsync(source.Run, ReadStep, done, total, null, ct);
    }

    /// <summary>Takes some of the new and changed files; true while there are more.</summary>
    private async Task<bool> ReadLotAsync(Source source, CancellationToken ct)
    {
        var todo = await db.QueryAsync("select path, bytes, modified from source_found where source = $1 and state in ('new', 'derive') order by path limit $2",
            static r => new Todo(r.GetString(0), r.GetInt64(1), r.GetInt64(2)), ct, source.Id, LotFiles);
        if (todo.Count == 0) return false;
        var max = PhotoLimits.MaxBytes((await db.QueryAsync("select value::text from instance_settings where key = $1", static r => r.GetString(0), ct, PhotoLimits.MaxMbKey)).FirstOrDefault());
        Directory.CreateDirectory(temp.Folder);
        foreach (var left in Directory.EnumerateFiles(temp.Folder)) File.Delete(left);       // of a run that was cut off

        var started = clock.GetTimestamp();
        var failedInARow = 0;
        var done = 0;
        foreach (var file in todo)
        {
            if (clock.GetElapsedTime(started) > Lot) break;
            var taken = await TakeAsync(source, file, max, ct);
            await db.ExecAsync("update source_found set state = $3 where source = $1 and path = $2", ct, source.Id, file.Path, taken ? "done" : "failed");
            if (!taken) await db.ExecAsync("update sources set failed = failed + 1 where id = $1", ct, source.Id);
            failedInARow = taken ? 0 : failedInARow + 1;
            // many files in a row that cannot be read: is the drive still there?
            if (failedInARow == 20 && !await access.AnswersAsync(source.Folder, ct)) throw new SourceUnreachableException();
            if (++done % 50 == 0) await ProgressAsync(source, ct);
        }
        await ProgressAsync(source, ct);
        return (await db.QueryAsync("select 1 from source_found where source = $1 and state in ('new', 'derive') limit 1", static r => true, ct, source.Id)).Count > 0;
    }

    /// <summary>One new or changed file into the library; false when it cannot be taken (no picture, too large, changed while it was read, not readable).</summary>
    private async Task<bool> TakeAsync(Source source, Todo file, long maxBytes, CancellationToken ct)
    {
        if (file.Bytes > maxBytes) return false;
        var opened = await access.OpenAsync(source.Folder, file.Path, ct);
        if (opened.State == OpenState.Unreachable) throw new SourceUnreachableException();
        if (opened.State != OpenState.Ok) return false;
        try
        {
            if (opened.Bytes != file.Bytes || opened.Modified != file.Modified) return false;       // being written: the next read takes it
            return await CopyAndSaveAsync(source, file, opened, ct);
        }
        finally { await access.CloseAsync(opened.File!); }
    }

    private async Task<bool> CopyAndSaveAsync(Source source, Todo file, OpenedSource opened, CancellationToken ct)
    {
        var tmp = Path.Combine(temp.Folder, Guid.NewGuid().ToString("N") + ".read");
        try
        {
            string type = "";
            byte[] sha;
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            await using (var from = access.Read(opened.File!, opened.Bytes))
            await using (var to = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
            {
                var buffer = new byte[256 * 1024];
                long total = 0;
                while (true)
                {
                    int n;
                    try { n = await from.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
                    if (n == 0) break;
                    if (total == 0)
                    {
                        type = FileKinds.Sniff(buffer.AsSpan(0, Math.Min(n, FileKinds.HeadBytes)));
                        if (!FileKinds.IsImage(type)) return false;            // the ending said picture, the first bytes do not
                    }
                    total += n;
                    hash.AppendData(buffer, 0, n);
                    await to.WriteAsync(buffer.AsMemory(0, n), ct);
                }
                if (total != file.Bytes) return false;
                sha = hash.GetHashAndReset();
            }
            var facts = ImageFacts.Read(tmp);
            if (facts.Width is not { } width || facts.Height is not { } height) return false;
            var asset = await SaveAsync(source, file, new AssetFacts(sha, file.Bytes, type, width, height, facts.Orientation, facts.TakenLocal, facts.Offset, facts.Latitude, facts.Longitude,
                PhotoIntake.Camera(facts.Make, facts.Model), facts.Lens), ct);
            if (asset is not { } saved) return true;              // the source was removed or read anew meanwhile: the next look at the job's row ends it
            if (!saved.Derived || !cache.Exists(sha, DerivedCache.Tile) || !cache.Exists(sha, DerivedCache.View)) await DeriveAsync(saved.Id, sha, tmp, ct);
            return true;
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    private async Task<(Guid Id, bool Derived)?> SaveAsync(Source source, Todo file, AssetFacts facts, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        for (var attempt = 0; ; attempt++)
        {
            await using var tx = await SqlTx.BeginAsync(db, ct);
            if (!await StillAsync(tx, source, ct)) return null;
            var existing = await tx.QueryAsync("select id, derived_at is not null, taken_local from assets where sha256 = $1 for share",
                static r => (Id: r.GetGuid(0), Derived: r.GetBoolean(1), Taken: r.IsDBNull(2) ? (DateTime?)null : r.GetDateTime(2)), ct, facts.Sha256);
            var (asset, derived) = existing.Count == 1 ? (existing[0].Id, existing[0].Derived) : (Guid.CreateVersion7(), false);
            if (existing.Count == 0 && !await PhotoWrites.InsertAssetAsync(tx, asset, null, facts, ct))
            {
                if (attempt < 2) continue;
                throw new InvalidOperationException("The asset could not be stored.");
            }
            await tx.ExecAsync("""
                insert into asset_files (source, path, asset, bytes, modified, generation) values ($1, $2, $3, $4, $5, $6)
                on conflict (source, path, asset) do update set bytes = excluded.bytes, modified = excluded.modified, missing_since = null
                """, ct, source.Id, file.Path, asset, file.Bytes, file.Modified, source.Generation);
            // a row that is there (in the timeline, in the bin, hidden) stays as it is: a read never brings back what a person put away
            var (shownAt, fromFile) = PhotoWrites.ShownAt(existing.Count == 1 ? existing[0].Taken : facts.TakenLocal, FileTimes.Wall(FileTimes.FromTicks(file.Modified), source.Zone, now), now);
            var added = await tx.ExecAsync("""
                insert into library_items (id, person, asset, file_name, shown_at, added_at, source, day_from_file) values ($1, $2, $3, $4, $5, $6, 'folder', $7)
                on conflict (person, asset) do nothing
                """, ct, Guid.CreateVersion7(), source.Person, asset, FileNames.Clean(Path.GetFileName(file.Path)), shownAt, now, fromFile);
            if (added == 1) await tx.ExecAsync("update sources set added = added + 1 where id = $1", ct, source.Id);
            await tx.CommitAsync(ct);
            return (asset, derived);
        }
    }

    private async Task DeriveAsync(Guid asset, byte[] sha, string path, CancellationToken ct)
    {
        try
        {
            var made = await ImageDerivatives.WebpAsync(path, DerivedCache.Sides, null, null, ct);
            foreach (var (side, bytes) in made) await cache.WriteAsync(sha, side, null, bytes, ct);
        }
        catch (ImageRefusedException refused)
        {
            log.LogWarning("Asset {Asset} of a folder gets no derived files: {Reason}", asset, refused.Reason);
            return;
        }
        await db.ExecAsync("update assets set derived_at = now() where id = $1", ct, asset);
    }

    // what is in the database for this source and was not found as it was: gone, or its bytes changed (the new ones have their own row by now). A file that could not be read keeps what it was.
    private const string CandidatesSql = """
        with live as (
          select a.path, a.asset, f.path is not null as listed, coalesce(f.bytes = a.bytes and f.modified = a.modified, false) as matched
          from asset_files a left join source_found f on f.source = a.source and f.path = a.path
          where a.source = $1 and a.missing_since is null
        ), here as (select distinct asset from live where matched), taken as (select distinct path from live where matched)
        select l.path, l.asset, h.asset is not null as moved
        from live l left join here h on h.asset = l.asset left join taken t on t.path = l.path
        where not l.matched and (t.path is not null
           or (not l.listed and not exists (select 1 from unnest($2::text[]) u where l.path = u or starts_with(l.path, u || '/'))))
        """;

    private async Task FinishAsync(Source source, CancellationToken ct)
    {
        // the last question before anything is marked: is the folder still there?
        if (!await access.AnswersAsync(source.Folder, ct)) { await EndAsync(source.Id, source.Generation, "unreachable", ct); return; }
        var now = clock.GetUtcNow();
        await using (var tx = await SqlTx.BeginAsync(db, ct))
        {
            if (!await StillAsync(tx, source, ct)) return;
            var (unlisted, truncated, asked) = (await tx.QueryAsync("select unlisted, truncated, asked from sources where id = $1", static r => (r.GetFieldValue<string[]>(0), r.GetBoolean(1), r.GetInt32(2)), ct, source.Id))[0];
            // a walk that stopped at its limit has not seen everything: it says nothing about what is missing
            var candidates = truncated ? [] : await tx.QueryAsync(CandidatesSql, static r => (Path: r.GetString(0), Asset: r.GetGuid(1), Moved: r.GetBoolean(2)), ct, source.Id, unlisted);
            // "half" is half of what was there before this read, or before the read whose question is still open: what a wrong drive brought in meanwhile does not count
            var basis = asked > 0 ? asked : source.Generation;
            var before = (await tx.QueryAsync("select count(*) from asset_files where source = $1 and missing_since is null and generation < $2", static r => r.GetInt64(0), ct, source.Id, basis))[0];
            var moved = candidates.Where(c => c.Moved).ToList();
            var gone = candidates.Where(c => !c.Moved).ToList();
            var ask = gone.Count * 2L > before && gone.Count > source.Approved;
            if (moved.Count > 0)
                await tx.ExecAsync("delete from asset_files a using unnest($2::text[], $3::uuid[]) as t(path, asset) where a.source = $1 and a.path = t.path and a.asset = t.asset", ct,
                    source.Id, moved.Select(c => c.Path).ToArray(), moved.Select(c => c.Asset).ToArray());
            if (!ask && gone.Count > 0)
                await tx.ExecAsync("update asset_files a set missing_since = $4 from unnest($2::text[], $3::uuid[]) as t(path, asset) where a.source = $1 and a.path = t.path and a.asset = t.asset", ct,
                    source.Id, gone.Select(c => c.Path).ToArray(), gone.Select(c => c.Asset).ToArray(), now);
            // a place that was missing and whose picture lies here again (under another name) is history
            await tx.ExecAsync("delete from asset_files a where a.source = $1 and a.missing_since is not null and exists (select 1 from asset_files b where b.source = $1 and b.asset = a.asset and b.missing_since is null)", ct, source.Id);
            await tx.ExecAsync("""
                update sources set state = $2, pending_missing = $3, approved_missing = 0, read_at = $4, asked = $5,
                       pictures = (select count(distinct asset) from asset_files where source = $1 and missing_since is null),
                       missing = (select count(distinct asset) from asset_files where source = $1 and missing_since is not null)
                where id = $1
                """, ct, source.Id, ask ? "confirm" : "ok", ask ? gone.Count : 0, now, ask ? basis : 0);
            await tx.ExecAsync("delete from source_found where source = $1", ct, source.Id);
            await tx.CommitAsync(ct);
        }
        await runs.StepAsync(source.Run, ReadStep, "done", ct);
        await runs.EndAsync(source.Run, "ok", ct);
    }
}
