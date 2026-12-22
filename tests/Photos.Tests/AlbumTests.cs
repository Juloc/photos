using System.Net;
using System.Text.Json;
using Base.Accounts;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using Photos.Albums;

namespace Photos.Tests;

/// <summary>
/// Albums, tags, captions, the zip and the tools: a stranger sees nothing of another person's, a foreign picture or album is "not found", what is in the bin or hidden leaves through no door, zip names stay in their folder, limits hold, an
/// AI's change can be undone.
/// </summary>
public sealed class AlbumTests
{
    [Fact]
    public async Task A_stranger_sees_no_album_picture_zip_hit_or_tool_answer_and_adds_nothing()
    {
        await using var s = await SourceKit.StartAsync();
        var owner = s.Member;
        var stranger = await s.Kit.AddPersonAsync("Stranger", "member");
        var mine = await AlbumKit.UploadAsync(s, owner, 8, "lake.png");
        var theirs = await AlbumKit.UploadAsync(s, stranger, 9, "other.png");
        var album = await AlbumKit.AlbumAsync(s, owner, "Secret Lake", mine);
        var foreign = await AlbumKit.AlbumAsync(s, stranger, "Mine");

        Assert.DoesNotContain("Secret Lake", await s.Text("/albums", stranger.Token));
        foreach (var path in new[] { $"/albums/{album}", $"/albums/{album}/zip", $"/albums/{album}/rename", $"/albums/{album}/delete", $"/p/{mine}/albums" })
            Assert.Equal(HttpStatusCode.NotFound, (await s.Get(path, stranger.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Post("/zip", stranger.Token, ("p", mine.ToString()))).StatusCode);
        // a foreign picture into an own album, an own picture into a foreign album, and the other ways to write
        Assert.Equal(HttpStatusCode.NotFound, (await s.Post($"/p/{theirs}/albums", owner.Token, ("album", foreign.ToString()))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Post($"/p/{theirs}/albums", stranger.Token, ("album", album.ToString()))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Post($"/albums/{album}/remove", stranger.Token, ("photo", mine.ToString()))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Post($"/albums/{album}/cover", stranger.Token, ("photo", mine.ToString()))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Post($"/albums/{album}/delete", stranger.Token)).StatusCode);
        Assert.Equal(1, await s.Count("select count(*) from albums where id = $1", album));
        Assert.Equal(1, await s.Count("select count(*) from album_items"));

        var token = await AlbumKit.ToolTokenAsync(s, stranger.Id, "add_to_album", "set_tags", "set_caption", "set_favourite", "move_to_bin", "rename_album", "remove_from_album", "create_album");
        foreach (var (tool, args) in new (string, object)[]
        {
            ("read_album", new { album }), ("read_photo", new { id = mine }), ("add_to_album", new { album = foreign, photos = new[] { mine } }), ("add_to_album", new { album, photos = new[] { theirs } }),
            ("set_tags", new { photos = new[] { mine }, add = new[] { "x" } }), ("set_caption", new { photo = mine, caption = "x" }), ("set_favourite", new { photos = new[] { mine }, on = true }),
            ("move_to_bin", new { photos = new[] { mine } }), ("rename_album", new { album, title = "Taken" }), ("remove_from_album", new { album, photos = new[] { mine } }),
            ("create_album", new { title = "With theirs", photos = new[] { mine } }),
        })
        {
            var (ok, text) = await AlbumKit.ToolAsync(s, token, tool, args);
            Assert.False(ok, tool);
            Assert.Contains("not_found", text);
        }
        Assert.DoesNotContain("Secret", (await AlbumKit.ToolAsync(s, token, "list_albums", new { })).Text);
        var search = (await AlbumKit.ToolAsync(s, token, "search_photos", new { words = "lake" })).Text;
        Assert.DoesNotContain(mine.ToString(), search);
        Assert.Equal(0, await s.Count("select count(*) from library_items where favourite or tags <> '{}' or caption <> '' or deleted_at is not null"));
        Assert.Equal(1, await s.Count("select count(*) from albums where title = 'Secret Lake'"));
    }

    [Fact]
    public async Task A_picture_in_the_bin_or_hidden_leaves_the_album_search_zip_and_tools_and_comes_back_with_a_restore()
    {
        await using var s = await SourceKit.StartAsync();
        var owner = s.Member;
        var one = await AlbumKit.UploadAsync(s, owner, 8, "one.png");
        s.Put("Pictures/two.png", SourceKit.Png(9));
        var source = await s.AddAsync("Pictures", owner.Id);
        await s.ReadAsync(source);
        var two = await s.AssetAt(source, "two.png");
        var album = await AlbumKit.AlbumAsync(s, owner, "Trip", one, two);
        var token = await AlbumKit.ToolTokenAsync(s, owner.Id);

        async Task Gone(Guid asset)
        {
            Assert.DoesNotContain(asset.ToString(), await s.Text($"/albums/{album}", owner.Token));
            Assert.DoesNotContain(asset.ToString(), (await AlbumKit.ToolAsync(s, token, "read_album", new { album })).Text);
            Assert.DoesNotContain(asset.ToString(), (await AlbumKit.ToolAsync(s, token, "search_photos", new { words = "trip" })).Text);
            Assert.False((await AlbumKit.ToolAsync(s, token, "read_photo", new { id = asset })).Ok);
            Assert.Single(await AlbumKit.ZipAsync(await s.Get($"/albums/{album}/zip", owner.Token)));
        }

        await s.Post($"/p/{one}/trash", owner.Token);
        await Gone(one);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Post("/zip", owner.Token, ("p", one.ToString()))).StatusCode);
        await s.Post($"/p/{one}/restore", owner.Token);
        Assert.Equal(2, (await AlbumKit.ZipAsync(await s.Get($"/albums/{album}/zip", owner.Token))).Count);
        Assert.Contains(one.ToString(), await s.Text($"/albums/{album}", owner.Token));

        // a picture of a folder that is deleted for good is only hidden: it stays away
        await s.Post($"/p/{two}/trash", owner.Token);
        await s.Post($"/p/{two}/delete", owner.Token);
        Assert.Equal(1, await s.Count("select count(*) from library_items where hidden_at is not null"));
        await Gone(two);
    }

    [Fact]
    public async Task Zip_names_stay_in_their_folder_doubles_are_numbered_and_a_silent_drive_is_named_in_the_zip()
    {
        await using var s = await SourceKit.StartAsync();
        var owner = s.Member;
        var a = await AlbumKit.UploadAsync(s, owner, 8, "x.png");
        var b = await AlbumKit.UploadAsync(s, owner, 9, "x.png");
        var c = await AlbumKit.UploadAsync(s, owner, 10, "x.png");
        var d = await AlbumKit.UploadAsync(s, owner, 11, "x.png");
        await s.Db.ExecuteAsync("update library_items set file_name = $2 where asset = $1", c, "../../etc/passwd");
        await s.Db.ExecuteAsync("update library_items set file_name = $2 where asset = $1", d, "..\\..\\a\nb\u202Egnp.png");
        s.Put("Pictures/drive.png", SourceKit.Png(12));
        var source = await s.AddAsync("Pictures", owner.Id);
        await s.ReadAsync(source);
        var far = await s.AssetAt(source, "drive.png");
        var album = await AlbumKit.AlbumAsync(s, owner, "../../Zip", a, b, c, d, far);

        var answer = await s.Get($"/albums/{album}/zip", owner.Token);
        Assert.Equal("attachment", answer.Content.Headers.ContentDisposition?.DispositionType);
        Assert.DoesNotContain("/", answer.Content.Headers.ContentDisposition!.FileName ?? "");
        var all = await AlbumKit.ZipAsync(answer);
        Assert.Equal(SourceKit.Png(12), all["drive.png"]);
        Assert.Contains("x.png", all.Keys);
        Assert.Contains("x (2).png", all.Keys);
        Assert.Contains("passwd", all.Keys);
        Assert.All(all.Keys, name => Assert.True(!name.Contains('/') && !name.Contains('\\') && name is not ".." && !name.StartsWith('.') && !name.Any(ch => char.IsControl(ch) || ch == '\u202E'), name));

        // the drive is gone: the file of the folder is left out and named
        Directory.Delete(Path.Combine(s.Root, "Pictures"), recursive: true);
        var without = await AlbumKit.ZipAsync(await s.Get($"/albums/{album}/zip", owner.Token));
        Assert.DoesNotContain("drive.png", without.Keys);
        Assert.Contains("drive.png", System.Text.Encoding.UTF8.GetString(without["nicht-enthalten.txt"]));
        Assert.Equal(5, without.Count);
    }

    [Fact]
    public async Task A_member_sees_the_album_and_its_pictures_but_not_the_owners_timeline_and_changes_nothing()
    {
        await using var s = await SourceKit.StartAsync();
        var owner = s.Member;
        var friend = await s.Kit.AddPersonAsync("Friend", "member");
        var shown = await AlbumKit.UploadAsync(s, owner, 8, "shown.png");
        var kept = await AlbumKit.UploadAsync(s, owner, 9, "kept.png");
        var album = await AlbumKit.AlbumAsync(s, owner, "Shared", shown);
        // no service adds a member yet: the row is written here
        await s.Db.ExecuteAsync("insert into album_members (album, person, role) values ($1, $2, 'view')", album, friend.Id);

        Assert.Contains("Shared", await s.Text("/albums", friend.Token));
        Assert.Contains(shown.ToString(), await s.Text($"/albums/{album}", friend.Token));
        Assert.Equal(HttpStatusCode.OK, (await s.Get($"/p/{shown}/original", friend.Token)).StatusCode);
        Assert.Single(await AlbumKit.ZipAsync(await s.Get($"/albums/{album}/zip", friend.Token)));
        Assert.Equal(HttpStatusCode.NotFound, (await s.Get($"/p/{kept}/original", friend.Token)).StatusCode);
        Assert.DoesNotContain(shown.ToString(), await s.Text("/", friend.Token));
        Assert.Equal(HttpStatusCode.NotFound, (await s.Get($"/p/{shown}", friend.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Post($"/albums/{album}/remove", friend.Token, ("photo", shown.ToString()))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Post($"/albums/{album}/delete", friend.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Get($"/albums/{album}/rename", friend.Token)).StatusCode);
    }

    [Fact]
    public async Task What_an_AI_changes_can_be_undone_once_by_its_person_and_what_cannot_be_is_refused()
    {
        await using var s = await SourceKit.StartAsync();
        var owner = s.Member;
        var photo = await AlbumKit.UploadAsync(s, owner, 8, "one.png");
        var token = await AlbumKit.ToolTokenAsync(s, owner.Id, "create_album", "rename_album", "add_to_album", "remove_from_album", "set_tags", "set_caption", "set_favourite", "move_to_bin", "restore_from_bin", "undo_change");

        async Task<Guid> Do(string tool, object args)
        {
            var (ok, text) = await AlbumKit.ToolAsync(s, token, tool, args);
            Assert.True(ok, tool + ": " + text);
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.GetProperty("id").GetGuid();
        }
        async Task Undo(Guid step) => Assert.True((await AlbumKit.ToolAsync(s, token, "undo_change", new { id = step })).Ok);
        Task<string> Row() => s.One<string>("select favourite::text || tags::text || caption || (deleted_at is null)::text from library_items where asset = $1", photo);

        var before = await Row();
        foreach (var (tool, args) in new (string, object)[]
        {
            ("set_favourite", new { photos = new[] { photo }, on = true }), ("set_tags", new { photos = new[] { photo }, add = new[] { "Lake", "lake" } }),
            ("set_caption", new { photo, caption = "By the water" }), ("move_to_bin", new { photos = new[] { photo } }),
        })
        {
            var step = await Do(tool, args);
            Assert.NotEqual(before, await Row());
            await Undo(step);
            Assert.Equal(before, await Row());
            Assert.False((await AlbumKit.ToolAsync(s, token, "undo_change", new { id = step })).Ok);       // once
        }
        Assert.False((await AlbumKit.ToolAsync(s, token, "set_favourite", new { photos = new[] { photo }, on = false })).Ok);       // nothing to change

        var made = await Do("create_album", new { title = "AI" });
        var album = await s.One<Guid>("select id from albums");
        var added = await Do("add_to_album", new { album, photos = new[] { photo } });
        var renamed = await Do("rename_album", new { album, title = "Better" });
        var removed = await Do("remove_from_album", new { album, photos = new[] { photo } });
        await Undo(removed);
        Assert.Equal(1, await s.Count("select count(*) from album_items"));
        await Undo(renamed);
        Assert.Equal("AI", await s.One<string>("select title from albums"));
        // another person cannot take the step, and an album with more in it than the step made is not deleted
        var other = await s.Kit.AddPersonAsync("Other", "member");
        var theirs = await AlbumKit.ToolTokenAsync(s, other.Id, "undo_change");
        Assert.False((await AlbumKit.ToolAsync(s, theirs, "undo_change", new { id = added })).Ok);
        Assert.False((await AlbumKit.ToolAsync(s, token, "undo_change", new { id = made })).Ok);
        await Undo(added);
        await Undo(made);
        Assert.Equal(0, await s.Count("select count(*) from albums"));

        // the dangerous ones always ask
        await s.Post($"/p/{photo}/trash", owner.Token);
        foreach (var (tool, args) in new (string, object)[] { ("delete_forever", new { photos = new[] { photo } }), ("delete_album", new { id = album }) })
        {
            var (ok, text) = await AlbumKit.ToolAsync(s, token, tool, args);
            Assert.False(ok);
            Assert.Contains("approval_needed", text);
        }
        Assert.Equal(1, await s.Count("select count(*) from library_items"));
    }

    [Fact]
    public async Task No_tool_answer_holds_a_coordinate()
    {
        await using var s = await SourceKit.StartAsync();
        var photo = await AlbumKit.UploadAsync(s, s.Member, 8, "one.png");
        await s.Db.ExecuteAsync("update assets set lat = 51.234567, lon = 9.876543 where id = $1", photo);
        var token = await AlbumKit.ToolTokenAsync(s, s.Member.Id);
        var read = (await AlbumKit.ToolAsync(s, token, "read_photo", new { id = photo })).Text;
        Assert.Contains("\"placeKnown\":true", read.Replace(" ", ""));
        var search = (await AlbumKit.ToolAsync(s, token, "search_photos", new { })).Text;
        Assert.Contains(photo.ToString(), search);
        foreach (var text in new[] { read, search }) { Assert.DoesNotContain("51.23", text); Assert.DoesNotContain("9.87", text); }
    }

    [Fact]
    public async Task An_album_that_an_AI_deleted_comes_back_with_its_pictures_and_the_limits_hold()
    {
        await using var s = await SourceKit.StartAsync();
        var owner = s.Member;
        var photo = await AlbumKit.UploadAsync(s, owner, 8, "one.png");
        var album = await AlbumKit.AlbumAsync(s, owner, "Back again", photo);

        await using var scope = s.Kit.App.Services.CreateAsyncScope();
        var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
        Assert.NotNull(await request.ResolveCallerAsync(owner.Token, default));
        var journal = new AiChangeJournal();
        request.NextWrite = new WriteHooks(Journal: journal);
        Assert.True((await request.Run(s.Kit.App.Services.GetRequiredService<DeleteAlbum>(), album, default)).Ok);
        Assert.Equal(0, await s.Count("select count(*) from albums"));
        Assert.Equal(1, await s.Count("select count(*) from library_items"));       // the pictures stay
        var archived = Assert.Single(journal.Archives);
        Assert.True((await request.Run(s.Kit.App.Services.GetRequiredService<RestoreAlbum>(), archived, default)).Ok);
        Assert.Equal(1, await s.Count("select count(*) from album_items where album = $1", album));

        var many = Enumerable.Range(0, 3001).Select(_ => ("p", Guid.NewGuid().ToString())).ToArray();
        Assert.Equal(HttpStatusCode.Conflict, (await s.Post("/zip", owner.Token, many)).StatusCode);
        var tooMany = await request.Run(s.Kit.App.Services.GetRequiredService<AddToAlbum>(), new AlbumPhotosInput(album, [.. Enumerable.Range(0, 201).Select(_ => Guid.NewGuid())]), default);
        Assert.Equal("invalid", tooMany.Error!.Code);
    }

    [Fact]
    public async Task The_album_pages_keep_their_budgets_and_show_cover_tags_and_caption()
    {
        await using var s = await SourceKit.StartAsync();
        var owner = s.Member;
        var photo = await AlbumKit.UploadAsync(s, owner, 8, "one.png");
        var album = await AlbumKit.AlbumAsync(s, owner, "Holidays", photo);
        await s.Db.ExecuteAsync("update library_items set caption = 'At the lake', tags = array['Water'] where asset = $1", photo);
        foreach (var path in new[] { "/albums", $"/albums/{album}", $"/p/{photo}", $"/p/{photo}/albums", "/favourites" })
        {
            var response = await s.Get(path, owner.Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var counts = response.Headers.GetValues("X-Base-Counts").Single();
            var calls = int.Parse(System.Text.RegularExpressions.Regex.Match(counts, @"calls=(\d+)").Groups[1].Value);
            var trips = int.Parse(System.Text.RegularExpressions.Regex.Match(counts, @"trips=(\d+)").Groups[1].Value);
            Assert.True(calls <= 3 && trips <= 3, $"{path}: {counts}");
        }
        var viewer = await s.Text($"/p/{photo}", owner.Token);
        Assert.Contains("At the lake", viewer);
        Assert.Contains("Water", viewer);
        Assert.Contains("Holidays", viewer);
    }
}
