using Base.Core;
using Base.Service;
using Base.Web;
using Photos.Library;

namespace Photos.Import;

/// <summary>
/// An administrator starts a move from Google and says for whom, exactly as with a source: the folder is one of the last look at the sources root (nobody types a path), the person one with an account. A folder there may hold another person's
/// pictures, so nobody else starts one. Again after it ended, it takes only what is new. False when a move for this person runs already.
/// </summary>
[Tool]
public sealed class StartImport(JobRuns runs, Jobs jobs, TimeProvider clock) : Service<StartImportInput, bool>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Sources);

    protected override async ValueTask<Result<bool>> Run(Call<StartImportInput> c)
    {
        var (folder, person) = (c.In.Folder ?? "", c.In.Person);
        var v = new Validator();
        if ((await c.Tx.QueryAsync("select 1 from source_root where id = 1 and $1 = any(folders)", static r => true, c.Ct, folder)).Count == 0) v.Fail("folder", Validator.NotValid);
        if ((await c.Tx.QueryAsync("select 1 from users where id = $1 and state = 'active'", static r => true, c.Ct, person)).Count == 0) v.Fail("person", Validator.NotValid);
        if (v.Error is { } wrong) return wrong;
        var had = await c.Tx.QueryAsync($"select i.state, i.run_id, i.generation, {ReadImport.Busy} from imports i where i.person = $1 for update",
            static r => (State: r.GetString(0), Run: r.IsDBNull(1) ? (long?)null : r.GetInt64(1), Generation: r.GetInt32(2), Busy: r.GetBoolean(3)), c.Ct, person);
        var before = had.FirstOrDefault();
        if (before.State is "running" or "waiting")
        {
            if (before.Busy) return false;
            if (before.Run is { } left) await runs.EndAsync(left, "google_failed", c.Ct);       // its job is gone: the run would stay open for ever
        }
        await c.Tx.ExecAsync("delete from import_entries where person = $1", c.Ct, person);
        await c.Tx.ExecAsync("delete from import_zips where person = $1", c.Ct, person);
        // the run is the person's: they follow their own move
        var run = await runs.StartAsync(GoogleImporter.RunKind, "Google Fotos", [new("zips", 1), new("facts", 1), new("take", 8), new("albums", 1)], person.ToString(), person.ToString(), c.Ct);
        var generation = before.Generation + 1;
        await c.Tx.ExecAsync("""
            insert into imports (person, folder, state, generation, run_id, started) values ($1, $2, 'running', $3, $4, $5)
            on conflict (person) do update set folder = $2, state = 'running', phase = 'list', generation = $3, run_id = $4, started = $5, ended = null, problem = null, waits = 0,
                added = 0, present = 0, albums = 0, without_json = 0, failed = 0, unsupported = 0, unsupported_kinds = ''
            """, c.Ct, person, folder, generation, run, clock.GetUtcNow());
        await jobs.QueueAsync(c.Tx, GoogleImporter.JobKind, $"{person:N}:{generation}:0", new ImportJob(person, generation, 0), null, c.Ct);
        return true;
    }
}
