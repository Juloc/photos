using Base.Web;

namespace Photos.Library;

/// <summary>The job "rebuild": one part of making small pictures again (<see cref="PictureRebuild"/>); queued only when a person presses for it.</summary>
public sealed class RebuildHandler(PictureRebuild rebuild) : IJobHandler
{
    public string Kind => PictureRebuild.JobKind;

    public async Task RunAsync(JobContext job, CancellationToken ct)
    {
        if (job.PayloadAs<RebuildJob>() is { } part) await rebuild.RunAsync(part, ct);
    }
}

/// <summary>The job "recover": one part of taking copies without a row into a library (<see cref="InboxRecovery"/>); queued only when an administrator presses for it.</summary>
public sealed class RecoverHandler(InboxRecovery recovery) : IJobHandler
{
    public string Kind => InboxRecovery.JobKind;

    public async Task RunAsync(JobContext job, CancellationToken ct)
    {
        if (job.PayloadAs<RecoverJob>() is { } part) await recovery.RunAsync(part, ct);
    }
}
