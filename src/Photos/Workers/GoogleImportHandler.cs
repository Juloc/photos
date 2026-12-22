using Base.Web;

namespace Photos.Import;

/// <summary>
/// The job "google": one part of a move from Google (<see cref="GoogleImporter"/>). Each part queues the next one behind what waits already, so the move is work of low priority and the inbox gets its turn. A drive that does not answer is a state of
/// the move, never a retry; a fault of the app is tried again, then the move says it failed (running it again goes on).
/// </summary>
public sealed class GoogleImportHandler(GoogleImporter importer) : IJobHandler
{
    public string Kind => GoogleImporter.JobKind;

    public int MaxTries => 3;

    public TimeSpan Lease => TimeSpan.FromMinutes(5);

    public async Task RunAsync(JobContext job, CancellationToken ct)
    {
        if (job.PayloadAs<ImportJob>() is not { } part) return;
        try { await importer.RunAsync(part, ct); }
        catch (Exception e) when (e is not OperationCanceledException && job.Tries >= MaxTries)
        {
            await importer.FailAsync(part.Person, part.Generation, "failed", ct);
            throw;
        }
    }
}
