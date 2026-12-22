using Base.Core;
using Base.Service;
using Base.Web;
using Photos.Library;

namespace Photos.Import;

/// <summary>
/// Starts the caller's move from Google from a folder of the choice list (never a typed path); again after it ended, it takes only what is new. False when it runs already. A folder whose export another person moves is theirs.
/// </summary>
[Tool]
public sealed class StartImport(JobRuns runs, Jobs jobs, TimeProvider clock) : Service<StartImportInput, bool>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write);

    protected override async ValueTask<Result<bool>> Run(Call<StartImportInput> c)
    {
        var folder = c.In.Folder ?? "";
        var v = new Validator();
        if ((await c.Tx.QueryAsync("select 1 from (" + ReadImport.Choices + ") choice where choice.f = $2", static r => true, c.Ct, c.UserId, folder)).Count == 0) v.Fail("folder", Validator.NotValid);
        if (v.Error is { } wrong) return wrong;
        var had = await c.Tx.QueryAsync($"select i.state, i.run_id, i.generation, {ReadImport.Busy} from imports i where i.person = $1 for update",
            static r => (State: r.GetString(0), Run: r.IsDBNull(1) ? (long?)null : r.GetInt64(1), Generation: r.GetInt32(2), Busy: r.GetBoolean(3)), c.Ct, c.UserId);
        var before = had.FirstOrDefault();
        if (before.State is "running" or "waiting")
        {
            if (before.Busy) return false;
            if (before.Run is { } left) await runs.EndAsync(left, "google_failed", c.Ct);       // its job is gone: the run would stay open for ever
        }
        // the folder is this person's from now on; two starting at once: one gets it
        await c.Tx.ExecAsync("insert into import_claims (folder, person) values ($1, $2) on conflict (folder) do nothing", c.Ct, folder, c.UserId);
        if ((await c.Tx.QueryAsync("select 1 from import_claims where folder = $1 and person = $2", static r => true, c.Ct, folder, c.UserId)).Count == 0)
        {
            v.Fail("folder", Validator.NotValid);
            return v.Error!;
        }
        await c.Tx.ExecAsync("delete from import_entries where person = $1", c.Ct, c.UserId);
        await c.Tx.ExecAsync("delete from import_zips where person = $1", c.Ct, c.UserId);
        var run = await runs.StartAsync(GoogleImporter.RunKind, "Google Fotos", [new("zips", 1), new("facts", 1), new("take", 8), new("albums", 1)], c.UserId.ToString(), c.UserId.ToString(), c.Ct);
        var generation = before.Generation + 1;
        await c.Tx.ExecAsync("""
            insert into imports (person, folder, state, generation, run_id, started) values ($1, $2, 'running', $3, $4, $5)
            on conflict (person) do update set folder = $2, state = 'running', phase = 'list', generation = $3, run_id = $4, started = $5, ended = null, problem = null, waits = 0,
                added = 0, present = 0, albums = 0, without_json = 0, failed = 0, unsupported = 0, unsupported_kinds = ''
            """, c.Ct, c.UserId, folder, generation, run, clock.GetUtcNow());
        await jobs.QueueAsync(c.Tx, GoogleImporter.JobKind, $"{c.UserId:N}:{generation}:0", new ImportJob(c.UserId, generation, 0), null, c.Ct);
        return true;
    }
}
