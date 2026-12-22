using Base.Data;
using Base.Web;
using Npgsql;

namespace Photos.Library;

/// <summary>The job "inbox": one part of the move from the inbox into the originals tree (<see cref="InboxMover"/>). Safe to run twice. A drive that does not answer is a state of the tree, never a failed job.</summary>
public sealed class InboxHandler(InboxMover mover, NpgsqlDataSource db, Jobs jobs) : IJobHandler
{
    public string Kind => InboxMover.JobKind;

    public async Task RunAsync(JobContext job, CancellationToken ct)
    {
        if (!await mover.PassAsync(ct)) return;
        await using var tx = await SqlTx.BeginAsync(db, ct);
        await jobs.QueueAsync(tx, InboxMover.JobKind, "more-" + Guid.CreateVersion7(), null, null, ct);
        await tx.CommitAsync(ct);
    }
}
