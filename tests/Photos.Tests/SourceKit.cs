using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Photos.Library;
using Photos.Sources;

namespace Photos.Tests;

/// <summary>A drive a test can watch and stop: every access is counted, and while <see cref="Hang"/> is set each one waits until it is let go (a drive that does not answer).</summary>
internal sealed class SpyFs : ISourceFs
{
    private readonly DiskSourceFs _disk = new();
    private readonly ManualResetEventSlim _go = new(initialState: true);
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    public bool Hang
    {
        set { if (value) _go.Reset(); else _go.Set(); }
    }

    private void Seen()
    {
        Interlocked.Increment(ref _calls);
        _go.Wait();
    }

    public IEnumerable<SourceEntry> List(string folder)
    {
        Seen();
        foreach (var e in _disk.List(folder)) yield return e;
    }

    public EntryKind? Kind(string path) { Seen(); return _disk.Kind(path); }
    public string RealFolder(string folder) { Seen(); return _disk.RealFolder(folder); }
    public ISourceFile OpenRead(string path) { Seen(); return _disk.OpenRead(path); }
}

/// <summary>An app with a sources root in a temporary folder, an administrator and a member, and the steps a person takes on the pages.</summary>
internal sealed partial class SourceKit : IAsyncDisposable
{
    [GeneratedRegex("name=\"_token\" value=\"([^\"]+)\"")]
    private static partial Regex Token();

    public AppKit Kit { get; private set; } = null!;
    public SpyFs Fs { get; } = new();
    public (Guid Id, string Token) Admin { get; private set; }
    public (Guid Id, string Token) Member { get; private set; }
    public NpgsqlDataSource Db => Kit.App.Services.GetRequiredService<NpgsqlDataSource>();
    public string Root => Kit.SourcesDir;

    /// <summary>The disk of the originals tree and the room of the data disk, both of which a test can change.</summary>
    public SpyTreeFs Tree { get; } = new();
    public FakeDisk Disk { get; } = new();

    /// <summary>The list of mounts the app reads (as /proc/self/mountinfo writes it).</summary>
    public string Mounts { get; set; } = "20 1 8:1 / / rw - ext4 /dev/sda1 rw\n";

    public static async Task<SourceKit> StartAsync(TimeSpan? limit = null, TimeSpan? treeLimit = null)
    {
        var s = new SourceKit();
        s.Kit = await AppKit.StartAsync(configure: b =>
        {
            b.Services.AddSingleton<ISourceFs>(s.Fs);
            if (limit is { } wait) b.Services.AddSingleton(new SourceGate(wait));
            b.Services.AddSingleton<ITreeFs>(s.Tree);
            if (treeLimit is { } treeWait) b.Services.AddSingleton(new TreeGate(new SourceGate(treeWait)));
            b.Services.AddSingleton<IDiskSpace>(s.Disk);
            b.Services.AddSingleton(new MountTable(() => s.Mounts));
        });
        s.Admin = await s.Kit.AddPersonAsync("Admin", "admin");
        s.Member = await s.Kit.AddPersonAsync("Mira", "member");
        Directory.CreateDirectory(s.Root);
        return s;
    }

    public async ValueTask DisposeAsync()
    {
        Fs.Hang = false;
        Tree.Hang = false;
        Tree.CutAt = null;
        await Kit.DisposeAsync();
    }

    /// <summary>A small picture made here (black, of this size), so two sizes are two pictures.</summary>
    public static byte[] Png(int side) => NetVips.Image.Black(side, side).WriteToBuffer(".png");

    public string Put(string relative, byte[] bytes)
    {
        var path = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public async Task<HttpResponseMessage> Get(string url, string session)
    {
        var request = Kit.Get(url, session);
        request.Headers.Add("Accept", "text/html");
        return await Kit.Client.SendAsync(request);
    }

    public async Task<string> Text(string url, string session) => await (await Get(url, session)).Content.ReadAsStringAsync();

    /// <summary>A form post as a browser sends it: with the session's token and the own origin.</summary>
    public async Task<HttpResponseMessage> Post(string url, string session, params (string Name, string Value)[] fields)
    {
        var token = Token().Match(await Text("/upload", session)).Groups[1].Value;
        Assert.NotEmpty(token);
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields.Select(f => KeyValuePair.Create(f.Name, f.Value)).Append(KeyValuePair.Create("_token", token))) };
        request.Headers.Add("Cookie", Kit.Get("/", session).Headers.GetValues("Cookie").Single());
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        request.Headers.Add("Accept", "text/html");
        return await Kit.Client.SendAsync(request);
    }

    /// <summary>Runs the queued work (the look for folders, the parts of a read, the purge) until none is left.</summary>
    public async Task WorkAsync()
    {
        var worker = Kit.App.Services.GetServices<IHostedService>().OfType<JobWorker>().Single();
        var until = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            while (await worker.RunOnceAsync(default)) { }
            if (await Db.CountAsync("select count(*) from jobs where state in ('waiting', 'running') and kind in ('folders', 'source', 'purge')") == 0) return;
            Assert.True(DateTime.UtcNow < until, "the jobs did not end");
            await Task.Delay(50);
        }
    }

    /// <summary>The administrator adds a first-level folder for a person, as on the page: look, then choose.</summary>
    public async Task<Guid> AddAsync(string folder, Guid person)
    {
        await Post("/sources/add", Admin.Token, ("do", "look"));
        await WorkAsync();
        var response = await Post("/sources/add", Admin.Token, ("folder", folder), ("person", person.ToString()));
        Assert.True((int)response.StatusCode is >= 300 and < 400, $"adding answered {(int)response.StatusCode}");
        return await One<Guid>("select id from sources where folder = $1 and person = $2", folder, person);
    }

    public async Task<string> ReadAsync(Guid source, string? session = null)
    {
        var response = await Post($"/sources/{source}/read", session ?? Admin.Token);
        Assert.True((int)response.StatusCode is >= 300 and < 400, $"read now answered {(int)response.StatusCode}");
        await WorkAsync();
        return await State(source);
    }

    public Task<string> State(Guid source) => One<string>("select state from sources where id = $1", source);

    public async Task<T> One<T>(string sql, params object[] args)
    {
        await using var cmd = Db.CreateCommand(sql);
        foreach (var a in args) cmd.Parameters.Add(new NpgsqlParameter { Value = a });
        return (T)(await cmd.ExecuteScalarAsync())!;
    }

    public Task<int> Count(string sql, params object[] args) => Db.CountAsync(sql, args);

    public Task<Guid> AssetAt(Guid source, string path) => One<Guid>("select asset from asset_files where source = $1 and path = $2 and missing_since is null", source, path);

    public async Task<bool> Sees(Guid person, Guid asset) => await Count("select count(*) from visible_assets($1) where asset_id = $2", person, asset) == 1;

    public int DerivedFiles()
    {
        var cache = Kit.App.Services.GetRequiredService<DerivedCache>().Root;
        return Directory.Exists(cache) ? Directory.GetFiles(cache, "*.webp", SearchOption.AllDirectories).Length : 0;
    }

    /// <summary>Everything below the sources root as it is now: names, sizes, times, rights and contents; links as links.</summary>
    public string Snapshot()
    {
        var lines = new List<string>();
        void Walk(string folder)
        {
            foreach (var info in new DirectoryInfo(folder).EnumerateFileSystemInfos().OrderBy(i => i.FullName, StringComparer.Ordinal))
            {
                var name = Path.GetRelativePath(Root, info.FullName);
                if (info.LinkTarget is { } target) lines.Add($"{name} -> {target}");
                else if (info is DirectoryInfo) { lines.Add($"{name}/ {info.LastWriteTimeUtc.Ticks}"); Walk(info.FullName); }
                else lines.Add($"{name} {((FileInfo)info).Length} {info.LastWriteTimeUtc.Ticks} {(OperatingSystem.IsWindows() ? 0 : (int)File.GetUnixFileMode(info.FullName))} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(info.FullName)))}");
            }
        }
        Walk(Root);
        return string.Join('\n', lines);
    }
}
