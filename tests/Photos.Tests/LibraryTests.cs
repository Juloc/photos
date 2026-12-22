using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Photos.Library;

namespace Photos.Tests;

/// <summary>
/// The security and the storage of the library, through the doors a browser uses (the upload and the file doors) on a throwaway database: a stranger reads nothing of another person's photo, a photo in the bin is not visible, the same bytes are one
/// asset with a row for each person, a file that is no picture (or an SVG) is refused, and the purge removes a file only when no library row holds it.
/// </summary>
public partial class LibraryTests
{
    [GeneratedRegex("name=\"_token\" value=\"([^\"]+)\"")]
    private static partial Regex Token();

    /// <summary>A small picture made here (no file of anybody's): a black picture of this size, as PNG.</summary>
    private static byte[] Png(int side) => NetVips.Image.Black(side, side).WriteToBuffer(".png");

    private static async Task<HttpResponseMessage> Upload(AppKit kit, string session, byte[] bytes, string name = "pic.png")
    {
        var page = await kit.Client.SendAsync(kit.Get("/upload", session));
        var token = Token().Match(await page.Content.ReadAsStringAsync()).Groups[1].Value;
        Assert.NotEmpty(token);
        var form = new MultipartFormDataContent { { new StringContent(token), "_token" } };
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", name);
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/photos/upload") { Content = form };
        request.Headers.Add("Cookie", kit.Get("/", session).Headers.GetValues("Cookie").Single());
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        request.Headers.Add("Accept", "application/json");
        return await kit.Client.SendAsync(request);
    }

    private static string[] Pictures(AppKit kit) =>
        Directory.Exists(Path.Combine(kit.DataDir, "originals"))
            ? [.. Directory.GetFiles(Path.Combine(kit.DataDir, "originals"), "*", SearchOption.AllDirectories).Where(f => !Path.GetFileName(f).StartsWith('.') && !f.Contains(".tmp"))]
            : [];

    private static async Task<Guid> AssetOf(NpgsqlDataSource db, Guid person)
    {
        await using var cmd = db.CreateCommand("select asset from library_items where person = $1");
        cmd.Parameters.Add(new NpgsqlParameter { Value = person });
        return (Guid)(await cmd.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task A_stranger_cannot_read_another_persons_asset_through_any_door_or_page()
    {
        await using var kit = await AppKit.StartAsync();
        var owner = await kit.AddPersonAsync("Owner", "member");
        var stranger = await kit.AddPersonAsync("Stranger", "member");
        Assert.Equal(HttpStatusCode.OK, (await Upload(kit, owner.Token, Png(8))).StatusCode);
        var asset = await AssetOf(kit.App.Services.GetRequiredService<NpgsqlDataSource>(), owner.Id);
        // the derived files exist (made here, not by the job), so the doors would serve them: only the view of the asset keeps the stranger out
        var db = kit.App.Services.GetRequiredService<NpgsqlDataSource>();
        await using (var cmd = db.CreateCommand("select sha256 from assets where id = $1")) { cmd.Parameters.Add(new NpgsqlParameter { Value = asset }); var sha = (byte[])(await cmd.ExecuteScalarAsync())!; foreach (var side in DerivedCache.Sides) await kit.App.Services.GetRequiredService<DerivedCache>().WriteAsync(sha, side, null, Png(4), default); }
        foreach (var path in new[] { $"/p/{asset}", $"/p/{asset}/tile", $"/p/{asset}/view", $"/p/{asset}/original" })
        {
            Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(kit.Get(path, owner.Token))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(kit.Get(path, stranger.Token))).StatusCode);
        }
        // the original of the owner is served as an attachment
        var original = await kit.Client.SendAsync(kit.Get($"/p/{asset}/original", owner.Token));
        Assert.Equal(HttpStatusCode.OK, original.StatusCode);
        Assert.Equal("attachment", original.Content.Headers.ContentDisposition?.DispositionType);
        // no session: no photo
        Assert.NotEqual(HttpStatusCode.OK, (await kit.Client.GetAsync($"/p/{asset}/original")).StatusCode);
    }

    [Fact]
    public async Task A_photo_in_the_bin_is_not_visible()
    {
        await using var kit = await AppKit.StartAsync();
        var owner = await kit.AddPersonAsync("Owner", "member");
        await Upload(kit, owner.Token, Png(9));
        var db = kit.App.Services.GetRequiredService<NpgsqlDataSource>();
        var asset = await AssetOf(db, owner.Id);
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(kit.Get($"/p/{asset}", owner.Token))).StatusCode);
        await db.ExecuteAsync("update library_items set deleted_at = now() where person = $1", owner.Id);
        foreach (var path in new[] { $"/p/{asset}", $"/p/{asset}/tile", $"/p/{asset}/view", $"/p/{asset}/original" })
            Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(kit.Get(path, owner.Token))).StatusCode);
        Assert.Equal(0, await db.CountAsync("select count(*) from visible_assets($1)", owner.Id));
        // the bin page shows it
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(kit.Get("/bin", owner.Token))).StatusCode);
    }

    [Fact]
    public async Task The_same_bytes_twice_are_one_asset_and_two_rows_for_two_people()
    {
        await using var kit = await AppKit.StartAsync();
        var a = await kit.AddPersonAsync("Anna", "member");
        var b = await kit.AddPersonAsync("Ben", "member");
        var bytes = Png(10);
        Assert.Equal(HttpStatusCode.OK, (await Upload(kit, a.Token, bytes, "one.png")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Upload(kit, b.Token, bytes, "two.png")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Upload(kit, a.Token, bytes, "again.png")).StatusCode);       // the same person twice adds nothing
        var db = kit.App.Services.GetRequiredService<NpgsqlDataSource>();
        Assert.Equal(1, await db.CountAsync("select count(*) from assets"));
        Assert.Equal(2, await db.CountAsync("select count(*) from library_items"));
        // one file on disk, in the tree, once the move has run
        await kit.SettleAsync();
        Assert.Single(Pictures(kit));
        Assert.Single(Directory.GetFiles(kit.App.Services.GetRequiredService<Inbox>().Folder));       // the copy stays until the tree was read again
    }

    [Fact]
    public async Task A_file_that_is_no_picture_or_is_an_svg_is_refused_and_leaves_nothing()
    {
        await using var kit = await AppKit.StartAsync();
        var a = await kit.AddPersonAsync("Anna", "member");
        var svg = System.Text.Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\"><script>alert(1)</script></svg>");
        var text = System.Text.Encoding.UTF8.GetBytes("just text");
        foreach (var bytes in new[] { svg, text })
        {
            var response = await Upload(kit, a.Token, bytes, "x.png");
            Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        }
        var db = kit.App.Services.GetRequiredService<NpgsqlDataSource>();
        Assert.Equal(0, await db.CountAsync("select count(*) from assets"));
        foreach (var folder in new[] { "originals", "inbox" }.Select(f => Path.Combine(kit.DataDir, f)))
            Assert.Empty(Directory.Exists(folder) ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories) : []);
    }

    [Fact]
    public async Task The_purge_removes_the_file_only_when_no_library_row_is_left()
    {
        await using var kit = await AppKit.StartAsync();
        var a = await kit.AddPersonAsync("Anna", "member");
        var b = await kit.AddPersonAsync("Ben", "member");
        var bytes = Png(11);
        await Upload(kit, a.Token, bytes);
        await Upload(kit, b.Token, bytes);
        var db = kit.App.Services.GetRequiredService<NpgsqlDataSource>();
        var cache = kit.App.Services.GetRequiredService<DerivedCache>();
        var inbox = kit.App.Services.GetRequiredService<Inbox>();
        var jobs = kit.App.Services.GetRequiredService<Base.Web.Jobs>();
        await kit.SettleAsync();
        var file = Assert.Single(Pictures(kit));

        await db.ExecuteAsync("update library_items set deleted_at = now() - interval '31 days' where person = $1", a.Id);
        Assert.Equal(0, await PhotoWrites.PurgeAsync(db, inbox, cache, jobs, DateTimeOffset.UtcNow, default));
        Assert.Equal(1, await db.CountAsync("select count(*) from library_items"));       // Anna's row went, Ben's holds the asset
        Assert.True(File.Exists(file));

        await db.ExecuteAsync("update library_items set deleted_at = now() - interval '29 days' where person = $1", b.Id);
        Assert.Equal(0, await PhotoWrites.PurgeAsync(db, inbox, cache, jobs, DateTimeOffset.UtcNow, default));       // 29 days: still in the bin
        Assert.True(File.Exists(file));

        await db.ExecuteAsync("update library_items set deleted_at = now() - interval '31 days' where person = $1", b.Id);
        Assert.Equal(1, await PhotoWrites.PurgeAsync(db, inbox, cache, jobs, DateTimeOffset.UtcNow, default));
        await kit.SettleAsync();
        Assert.False(File.Exists(file));
        Assert.Equal(0, await db.CountAsync("select count(*) from assets"));
    }
}

internal static class TestSql
{
    public static async Task ExecuteAsync(this NpgsqlDataSource db, string sql, params object[] args)
    {
        await using var cmd = db.CreateCommand(sql);
        foreach (var a in args) cmd.Parameters.Add(new NpgsqlParameter { Value = a });
        await cmd.ExecuteNonQueryAsync();
    }

    public static async Task<int> CountAsync(this NpgsqlDataSource db, string sql, params object[] args)
    {
        await using var cmd = db.CreateCommand(sql);
        foreach (var a in args) cmd.Parameters.Add(new NpgsqlParameter { Value = a });
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }
}
