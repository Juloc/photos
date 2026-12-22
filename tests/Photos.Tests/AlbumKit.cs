using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Photos.Tests;

/// <summary>What the tests of the albums do: upload a picture as a person, call a tool through the tool door with a token, and look into a zip.</summary>
internal static partial class AlbumKit
{
    [GeneratedRegex("name=\"_token\" value=\"([^\"]+)\"")]
    private static partial Regex FormToken();

    /// <summary>Uploads a small picture and returns its asset.</summary>
    public static async Task<Guid> UploadAsync(SourceKit s, (Guid Id, string Token) person, int side, string name)
    {
        Assert.Equal(HttpStatusCode.OK, (await TryUploadAsync(s, person, side, name)).StatusCode);
        return await s.One<Guid>("select asset from library_items where person = $1 order by added_at desc, id desc limit 1", person.Id);
    }

    /// <summary>Uploads a small picture as the page's script does and returns the answer.</summary>
    public static async Task<HttpResponseMessage> TryUploadAsync(SourceKit s, (Guid Id, string Token) person, int side, string name)
    {
        var token = FormToken().Match(await s.Text("/upload", person.Token)).Groups[1].Value;
        var form = new MultipartFormDataContent { { new StringContent(token), "_token" } };
        var file = new ByteArrayContent(SourceKit.Png(side));
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", name);
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/photos/upload") { Content = form };
        request.Headers.Add("Cookie", s.Kit.Get("/", person.Token).Headers.GetValues("Cookie").Single());
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        request.Headers.Add("Accept", "application/json");
        return await s.Kit.Client.SendAsync(request);
    }

    /// <summary>A new album through the page; returns its id.</summary>
    public static async Task<Guid> AlbumAsync(SourceKit s, (Guid Id, string Token) person, string title, params Guid[] photos)
    {
        var answer = await s.Post("/albums/new", person.Token, ("title", title));
        Assert.Equal(HttpStatusCode.SeeOther, answer.StatusCode);
        var id = Guid.Parse(answer.Headers.Location!.ToString().Split('/')[^1]);
        foreach (var photo in photos) Assert.Equal(HttpStatusCode.SeeOther, (await s.Post($"/p/{photo}/albums", person.Token, ("album", id.ToString()))).StatusCode);
        return id;
    }

    /// <summary>A token of the person for the tool door, with the given tools freed ("do it and tell").</summary>
    public static async Task<string> ToolTokenAsync(SourceKit s, Guid person, params string[] freed)
    {
        var store = s.Kit.App.Services.GetRequiredService<AccessTokenStore>();
        await using var tx = await Base.Data.SqlTx.BeginAsync(s.Db, default);
        var made = await store.CreateAsync(tx, person, person, "test", 1, readOnly: false, DateTimeOffset.UtcNow, default);
        await tx.CommitAsync(default);
        foreach (var tool in freed)
            await s.Db.ExecuteAsync("insert into freed_tools (user_id, tool, mode, freed_at) values ($1, $2, $3, now())", person, tool, tool == "undo_change" ? "free" : "do_and_tell");
        return made!.Token;
    }

    /// <summary>One tool call: whether it worked, and the text of its answer (the data, or why it was refused).</summary>
    public static async Task<(bool Ok, string Text)> ToolAsync(SourceKit s, string token, string tool, object arguments)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/mcp/v1")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name = tool, arguments } }), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await s.Kit.Client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{tool}: {(int)response.StatusCode} {body}");
        using var doc = JsonDocument.Parse(body);
        var result = doc.RootElement.GetProperty("result");
        var ok = !(result.TryGetProperty("isError", out var error) && error.GetBoolean());
        return (ok, result.GetProperty("content")[0].GetProperty("text").GetString()!);
    }

    /// <summary>A tool call that may be refused before it runs (no permission: an error of the protocol, not of the tool).</summary>
    public static async Task<(bool Ok, string Text)> TryToolAsync(SourceKit s, string token, string tool, object arguments)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/mcp/v1")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name = tool, arguments } }), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await s.Kit.Client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        if (response.StatusCode != HttpStatusCode.OK) return (false, body);
        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("result", out var result)) return (false, body);
        return (!(result.TryGetProperty("isError", out var error) && error.GetBoolean()), body);
    }

    public static async Task<Dictionary<string, byte[]>> ZipAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
        using var zip = new ZipArchive(new MemoryStream(await response.Content.ReadAsByteArrayAsync()), ZipArchiveMode.Read);
        return zip.Entries.ToDictionary(e => e.FullName, e => { using var into = new MemoryStream(); using var from = e.Open(); from.CopyTo(into); return into.ToArray(); });
    }
}
