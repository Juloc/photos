using Base.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Photos.Library;

namespace Photos.Tests;

/// <summary>What the tests of the tree, the inbox and the purge do with the app of a <see cref="SourceKit"/>.</summary>
internal sealed partial class SourceKit
{
    /// <summary>Runs every job that is due, until none is left (a job that waits for later stays).</summary>
    public async Task SettleAsync()
    {
        var worker = Kit.App.Services.GetServices<IHostedService>().OfType<JobWorker>().Single();
        var until = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            while (await worker.RunOnceAsync(default)) { }
            if (await Db.CountAsync("select count(*) from jobs where state = 'running' or (state = 'waiting' and run_after <= now())") == 0) return;
            Assert.True(DateTime.UtcNow < until, "the jobs did not end");
            await Task.Delay(50);
        }
    }

    /// <summary>The nightly purge as it runs this long from now.</summary>
    public async Task PurgeAsync(TimeSpan later)
    {
        var services = Kit.App.Services;
        await PhotoWrites.PurgeAsync(Db, services.GetRequiredService<OriginalsRoot>(), services.GetRequiredService<DerivedCache>(), DateTimeOffset.UtcNow + later, default);
        await SettleAsync();
    }

    /// <summary>The files of the originals tree that are pictures (not the temporary folder, not the marker).</summary>
    public string[] TreeFiles()
    {
        var root = Path.Combine(Kit.DataDir, "originals");
        return Directory.Exists(root)
            ? [.. Directory.GetFiles(root, "*", SearchOption.AllDirectories).Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar).Any(p => p.StartsWith('.')))]
            : [];
    }
}
