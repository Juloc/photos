using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace Photos.Tests;

/// <summary>A picture without a day taken stands at the time of its file (a folder's file time, the browser's file time of an upload), else at the day it was added; the facts say where the day is from.</summary>
public sealed partial class FileDayTests
{
    [GeneratedRegex("name=\"_token\" value=\"([^\"]+)\"")]
    private static partial Regex Token();

    private static readonly DateTime Then = new(2019, 5, 4, 10, 30, 0, DateTimeKind.Utc);

    [Fact]
    public async Task A_file_of_a_folder_stands_at_its_file_time_and_an_older_row_is_corrected_by_the_next_read()
    {
        await using var s = await SourceKit.StartAsync();
        File.SetLastWriteTimeUtc(s.Put("Pictures/old.png", SourceKit.Png(8)), Then);
        var source = await s.AddAsync("Pictures", s.Member.Id);
        Assert.Equal("ok", await s.ReadAsync(source));
        var asset = await s.AssetAt(source, "old.png");
        Assert.Equal(Then.Ticks, (await s.One<DateTime>("select shown_at from library_items where asset = $1", asset)).Ticks);
        Assert.True(await s.One<bool>("select day_from_file from library_items where asset = $1", asset));
        Assert.Contains("Tag aus der Datei", await s.Text($"/p/{asset}", s.Member.Token));

        // a row of an earlier version, at the day it was added: the next read moves it, although the file is unchanged
        await s.Db.ExecuteAsync("update library_items set shown_at = timestamp '2026-01-01', day_from_file = false where asset = $1", asset);
        Assert.Equal("ok", await s.ReadAsync(source));
        Assert.Equal(Then.Ticks, (await s.One<DateTime>("select shown_at from library_items where asset = $1", asset)).Ticks);
    }

    [Fact]
    public async Task An_upload_stands_at_the_browsers_file_time_and_without_one_at_the_day_it_was_added()
    {
        await using var s = await SourceKit.StartAsync();
        await Upload(s, ((DateTimeOffset)Then).ToUnixTimeMilliseconds().ToString(), SourceKit.Png(8));
        await Upload(s, null, SourceKit.Png(9));
        await Upload(s, "1,x", SourceKit.Png(10));
        Assert.Equal(1, await s.Count("select count(*) from library_items where day_from_file and shown_at = $1", DateTime.SpecifyKind(Then, DateTimeKind.Unspecified)));
        Assert.Equal(2, await s.Count("select count(*) from library_items where not day_from_file and shown_at > timestamp '2020-01-01'"));
    }

    private static async Task Upload(SourceKit s, string? times, byte[] bytes)
    {
        var token = Token().Match(await s.Text("/upload", s.Member.Token)).Groups[1].Value;
        var form = new MultipartFormDataContent { { new StringContent(token), "_token" } };
        if (times is not null) form.Add(new StringContent(times), "times");
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "scan.png");
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/photos/upload") { Content = form };
        request.Headers.Add("Cookie", s.Kit.Get("/", s.Member.Token).Headers.GetValues("Cookie").Single());
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        request.Headers.Add("Accept", "application/json");
        Assert.Equal(HttpStatusCode.OK, (await s.Kit.Client.SendAsync(request)).StatusCode);
    }
}
