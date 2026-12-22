using System.Security.Cryptography;
using Base.Data;
using Base.Service;
using Base.Web;
using Base.Web.Files;
using Base.Web.Images;
using Npgsql;

namespace Photos.Library;

/// <summary>
/// An administrator takes the copies of the inbox that no row knows into a library again (after a database was restored from a backup): each goes the way of an upload, its facts and hash read anew. A part at a time.
/// </summary>
public sealed class InboxRecovery(NpgsqlDataSource db, Inbox inbox, DerivedCache cache, Jobs jobs, Zones zones, TimeProvider clock)
{
    public const string JobKind = "recover";

    private static readonly TimeSpan Lot = TimeSpan.FromSeconds(20);

    public async Task RunAsync(RecoverJob job, CancellationToken ct)
    {
        var copies = await db.QueryAsync("select asset, written from inbox_orphans where not done and written <= $1 and asset > $2 order by asset limit 100",
            static r => (Asset: r.GetGuid(0), Written: r.GetFieldValue<DateTimeOffset>(1)), ct, clock.GetUtcNow() - InboxKeeper.OrphanReady, job.After);
        if (copies.Count == 0) return;
        var zone = (await db.QueryAsync($$"""
            select (select value #>> '{}' from user_settings where user_id = u.id and key = '{{Zones.Key}}'), (select value #>> '{}' from user_settings where user_id = u.id and key = '{{Zones.DeviceKey}}')
            from users u where u.id = $1 and u.state = 'active'
            """, r => zones.Known(r.IsDBNull(0) ? null : r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1)) ?? zones.Default, ct, job.Person)).FirstOrDefault();
        if (zone is null) return;                  // the person is gone or blocked
        var started = System.Diagnostics.Stopwatch.StartNew();
        var after = job.After;
        foreach (var (asset, written) in copies)
        {
            if (started.Elapsed > Lot) break;
            await TakeAsync(job.Person, zone, asset, written, ct);
            after = asset;
        }
        var next = job with { After = after, Part = job.Part + 1 };
        await using var tx = await SqlTx.BeginAsync(db, ct);
        await jobs.QueueAsync(tx, JobKind, $"{next.Person:N}:{next.Part}", next, null, ct);
        await tx.CommitAsync(ct);
    }

    private async Task TakeAsync(Guid person, TimeZoneInfo zone, Guid copy, DateTimeOffset written, CancellationToken ct)
    {
        if (inbox.Find(copy) is not { } path) { await db.ExecAsync("delete from inbox_orphans where asset = $1", ct, copy); return; }
        var head = new byte[FileKinds.HeadBytes];
        int have;
        byte[] sha;
        long bytes;
        await using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true))
        {
            have = await file.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct);
            file.Position = 0;
            sha = await SHA256.HashDataAsync(file, ct);
            bytes = file.Length;
        }
        var type = FileKinds.Sniff(head.AsSpan(0, have));
        var facts = FileKinds.IsImage(type) ? ImageFacts.Read(path) : ImageFacts.Empty;
        if (bytes == 0 || facts.Width is not { } width || facts.Height is not { } height)
        {
            await db.ExecAsync("update inbox_orphans set done = true where asset = $1", ct, copy);       // no picture: it stays for its 30 days
            return;
        }
        var draft = new PhotoDraft(path, sha, bytes, type, width, height, facts.Orientation, facts.TakenLocal, facts.Offset, facts.Latitude, facts.Longitude,
            PhotoIntake.Camera(facts.Make, facts.Model), facts.Lens, "")
        { FileTime = written, Derived = await cache.MakeAsync(sha, path, null, null, ct) is null, KeepSource = true };
        await using var tx = await SqlTx.BeginAsync(db, ct);
        await PhotoWrites.SaveAsync(tx, person, draft, zone, inbox, jobs, clock, ct);
        // taken: its file has a new name now, or (the picture was there with a copy of its own) it stays for its 30 days
        if (File.Exists(path)) await tx.ExecAsync("update inbox_orphans set done = true where asset = $1", ct, copy);
        else await tx.ExecAsync("delete from inbox_orphans where asset = $1", ct, copy);
        await tx.CommitAsync(ct);
    }
}
