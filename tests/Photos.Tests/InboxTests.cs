using System.Net;
using Photos.Library;

namespace Photos.Tests;

/// <summary>
/// The inbox and the sleeping drive (decision 11): a picture is usable at once while the drive hangs, is full or is not there; there is a complete copy at every moment of a move, also when the power goes; an empty folder is never filled; an upload
/// is refused at the limit; no start and no page view touches the tree.
/// </summary>
public sealed class InboxTests
{
    private static Task<string> State(SourceKit s) => s.One<string>("select coalesce((select state from originals_tree where id = 1), 'none')");

    private static async Task<SourceKit> StartAsync(TimeSpan? treeLimit = null)
    {
        var s = await SourceKit.StartAsync(treeLimit: treeLimit);
        s.Kit.PauseJobs();
        return s;
    }

    private static Task RetryNowAsync(SourceKit s) => s.Db.ExecuteAsync("update originals_tree set next_try = now() - interval '1 second'");

    /// <summary>The picture has a complete copy: in the inbox, or in the tree where its row says it is.</summary>
    private static async Task AssertCompleteAsync(SourceKit s, Guid asset, byte[] bytes)
    {
        var inbox = s.InboxFiles().SingleOrDefault(f => Path.GetFileNameWithoutExtension(f) == asset.ToString("N"));
        var path = await s.One<string>("select coalesce(path, '') from assets where id = $1", asset);
        var inTree = path.Length > 0 && File.Exists(Path.Combine(s.TreeRoot, path)) && (await File.ReadAllBytesAsync(Path.Combine(s.TreeRoot, path))).SequenceEqual(bytes);
        var inInbox = inbox is not null && (await File.ReadAllBytesAsync(inbox)).SequenceEqual(bytes) && await s.Count("select count(*) from assets where id = $1 and inbox_since is not null", asset) == 1;
        Assert.True(inTree || inInbox, "no complete copy");
    }

    private static async Task AssertMovedAsync(SourceKit s, Guid asset, byte[] bytes)
    {
        var path = await s.One<string>("select path from assets where id = $1", asset);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(s.TreeRoot, path)));
        Assert.Equal(0, await s.Count("select count(*) from assets where inbox_since is not null"));
        Assert.Empty(s.InboxFiles());
        Assert.Empty(Directory.Exists(Path.Combine(s.TreeRoot, ".tmp")) ? Directory.GetFiles(Path.Combine(s.TreeRoot, ".tmp")) : []);
    }

    [Fact]
    public async Task No_start_no_page_view_and_no_health_check_touches_the_tree_and_the_picture_is_usable_from_the_inbox()
    {
        await using var s = await StartAsync();
        var owner = s.Member;
        var photo = await AlbumKit.UploadAsync(s, owner, 8, "one.png");
        foreach (var path in new[] { "/", "/sources", "/favourites", $"/p/{photo}", $"/p/{photo}/tile", $"/p/{photo}/view", "/upload", "/bin", "/settings" })
            Assert.Equal(HttpStatusCode.OK, (await s.Get(path, owner.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await s.Kit.Client.GetAsync("/api/health")).StatusCode);
        var original = await s.Get($"/p/{photo}/original", owner.Token);
        Assert.Equal(SourceKit.Png(8), await original.Content.ReadAsByteArrayAsync());
        Assert.Equal(0, s.Tree.Calls);
        Assert.Contains("Wartende Bilder: 1", await s.Text("/sources", owner.Token));
        Assert.DoesNotContain("Wartende Bilder", await s.Text("/sources", (await s.Kit.AddPersonAsync("Other", "member")).Token));       // another person's pictures are not counted
        Assert.Contains("Wartende Bilder: 1", await s.Text("/sources", s.Admin.Token));

        await s.SettleAsync();
        Assert.True(s.Tree.Calls > 0);
        await AssertMovedAsync(s, photo, SourceKit.Png(8));
        Assert.Equal("ok", await State(s));
        Assert.DoesNotContain("Wartende Bilder", await s.Text("/sources", owner.Token));
        Assert.Equal(SourceKit.Png(8), await (await s.Get($"/p/{photo}/original", owner.Token)).Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task A_hanging_drive_is_tried_again_after_growing_pauses_of_at_most_an_hour()
    {
        await using var s = await StartAsync(TimeSpan.FromMilliseconds(300));
        var owner = s.Member;
        s.Tree.Hang = true;
        var photo = await AlbumKit.UploadAsync(s, owner, 8, "one.png");
        await s.SettleAsync();
        Assert.Equal("unreachable", await State(s));
        await AssertCompleteAsync(s, photo, SourceKit.Png(8));
        Assert.Equal(HttpStatusCode.OK, (await s.Get($"/p/{photo}/original", owner.Token)).StatusCode);
        Assert.Contains("nicht geantwortet", await s.Text("/sources", owner.Token));
        Assert.Equal(1, await s.Count("select count(*) from jobs where kind = 'inbox' and state = 'waiting' and run_after > now()"));

        // until then the drive is not asked again, also not for another upload
        var calls = s.Tree.Calls;
        await AlbumKit.UploadAsync(s, owner, 9, "two.png");
        await s.SettleAsync();
        Assert.Equal(calls, s.Tree.Calls);

        var minutes = new List<int>();
        for (var i = 0; i < 8; i++)
        {
            await RetryNowAsync(s);
            Assert.False(await s.Mover.PassAsync(default));
            minutes.Add((int)Math.Round((double)await s.One<decimal>("select extract(epoch from next_try - now()) / 60 from originals_tree")));
        }
        Assert.Equal([2, 4, 8, 16, 32, 60, 60, 60], minutes);

        s.Tree.Hang = false;
        await Task.Delay(200);       // the hung access comes back and frees the gate
        await RetryNowAsync(s);
        Assert.False(await s.Mover.PassAsync(default));
        Assert.Equal("ok", await State(s));
        Assert.Equal(2, s.TreeFiles().Length);
        Assert.Empty(s.InboxFiles());
    }

    [Fact]
    public async Task A_full_drive_leaves_the_picture_in_the_inbox_and_no_half_file_in_the_tree()
    {
        await using var s = await StartAsync();
        await AlbumKit.UploadAsync(s, s.Member, 7, "first.png");
        await s.Mover.PassAsync(default);       // the tree has its marker now
        s.Tree.Full = true;
        var photo = await AlbumKit.UploadAsync(s, s.Member, 8, "one.png");
        await s.Mover.PassAsync(default);
        Assert.Equal("unwritable", await State(s));
        await AssertCompleteAsync(s, photo, SourceKit.Png(8));
        Assert.Single(s.TreeFiles());
        Assert.Empty(Directory.GetFiles(Path.Combine(s.TreeRoot, ".tmp")));
        s.Tree.Full = false;
        await RetryNowAsync(s);
        await s.Mover.PassAsync(default);
        await AssertMovedAsync(s, photo, SourceKit.Png(8));
    }

    [Theory]
    [InlineData("create")]
    [InlineData("write")]
    [InlineData("flush")]
    [InlineData("rename")]
    [InlineData("flushfolder")]
    [InlineData("written")]
    [InlineData("switched")]
    public async Task When_the_power_goes_at_any_step_of_a_move_a_complete_copy_is_left_and_the_move_ends_later(string step)
    {
        await using var s = await StartAsync();
        var first = await AlbumKit.UploadAsync(s, s.Member, 7, "first.png");
        await s.Mover.PassAsync(default);       // the tree has its marker now
        var photo = await AlbumKit.UploadAsync(s, s.Member, 8, "one.png");

        if (step is "written" or "switched") s.Mover.AtStep = done => { if (done == step) { s.Tree.Cut(); throw new PowerCutException(); } };
        else s.Tree.CutAt = step;
        await Assert.ThrowsAsync<PowerCutException>(() => s.Mover.PassAsync(default));
        await AssertCompleteAsync(s, photo, SourceKit.Png(8));
        await AssertCompleteAsync(s, first, SourceKit.Png(7));

        s.Mover.AtStep = null;
        s.Tree.CutAt = null;       // the power is back
        await s.Mover.PassAsync(default);
        await AssertMovedAsync(s, photo, SourceKit.Png(8));
        Assert.Equal(2, s.TreeFiles().Length);       // the copy that was there is taken over, not made twice
    }

    [Fact]
    public async Task A_folder_without_the_marker_is_never_filled_and_an_older_tree_gets_its_marker_only_when_its_files_are_there()
    {
        await using var s = await StartAsync();
        var one = await AlbumKit.UploadAsync(s, s.Member, 8, "one.png");
        await s.Mover.PassAsync(default);
        Assert.True(File.Exists(Path.Combine(s.TreeRoot, OriginalsTree.MarkerName)));

        // the drive is not mounted: an empty folder stands where the tree was
        var away = s.TreeRoot + ".away";
        Directory.Move(s.TreeRoot, away);
        Directory.CreateDirectory(s.TreeRoot);
        var two = await AlbumKit.UploadAsync(s, s.Member, 9, "two.png");
        await s.Mover.PassAsync(default);
        Assert.Equal("not_there", await State(s));
        Assert.Empty(Directory.GetFileSystemEntries(s.TreeRoot));
        await AssertCompleteAsync(s, two, SourceKit.Png(9));
        var missing = await s.Get($"/p/{one}/original", s.Member.Token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, missing.StatusCode);
        Assert.Contains("nicht erreichbar", await missing.Content.ReadAsStringAsync());

        // an installation of before the marker: the database knows a file, the folder is empty
        await s.Db.ExecuteAsync("delete from originals_tree");
        await s.Mover.PassAsync(default);
        Assert.Equal("not_there", await State(s));
        Assert.Empty(Directory.GetFileSystemEntries(s.TreeRoot));

        // and with its files there it is taken and marked
        Directory.Delete(s.TreeRoot);
        Directory.Move(away, s.TreeRoot);
        File.Delete(Path.Combine(s.TreeRoot, OriginalsTree.MarkerName));
        await s.Db.ExecuteAsync("delete from originals_tree");
        await s.Mover.PassAsync(default);
        Assert.Equal("ok", await State(s));
        Assert.True(File.Exists(Path.Combine(s.TreeRoot, OriginalsTree.MarkerName)));
        await AssertMovedAsync(s, two, SourceKit.Png(9));
    }

    [Fact]
    public async Task A_file_under_the_wanted_name_that_is_another_picture_is_never_overwritten()
    {
        await using var s = await StartAsync();
        var photo = await AlbumKit.UploadAsync(s, s.Member, 8, "one.png");
        var sha = await s.One<byte[]>("select sha256 from assets where id = $1", photo);
        var wanted = Path.Combine(s.TreeRoot, OriginalPaths.Relative(null, sha, "image/png"));
        Directory.CreateDirectory(Path.GetDirectoryName(wanted)!);
        var bytes = SourceKit.Png(8);
        bytes[^1] ^= 1;       // the same size, other bytes
        await File.WriteAllBytesAsync(wanted, bytes);
        await s.Mover.PassAsync(default);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(wanted));
        Assert.EndsWith("_2.png", await s.One<string>("select path from assets where id = $1", photo));
        await AssertMovedAsync(s, photo, SourceKit.Png(8));
    }

    [Fact]
    public async Task A_damaged_inbox_copy_stays_and_does_not_hold_up_the_others()
    {
        await using var s = await StartAsync();
        var bad = await AlbumKit.UploadAsync(s, s.Member, 8, "bad.png");
        var good = await AlbumKit.UploadAsync(s, s.Member, 9, "good.png");
        var copy = s.Inbox.PathOf(bad, "image/png");
        await File.WriteAllBytesAsync(copy, [1, 2, 3]);
        await s.Mover.PassAsync(default);
        Assert.True(File.Exists(copy));
        Assert.Equal(1, await s.Count("select count(*) from assets where id = $1 and inbox_since is not null and inbox_tries = 1", bad));
        Assert.Equal(1, await s.Count("select count(*) from assets where id = $1 and path is not null", good));
        Assert.Single(s.TreeFiles());
    }

    [Fact]
    public async Task An_upload_is_refused_when_the_inbox_is_at_its_limit_or_the_disk_nearly_full()
    {
        await using var s = await StartAsync();
        async Task<HttpResponseMessage> Refused(int side)
        {
            var response = await AlbumKit.TryUploadAsync(s, s.Member, side, "x.png");
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Contains("photos.inbox_full", await response.Content.ReadAsStringAsync());
            return response;
        }
        s.Disk.Left = Inbox.KeepFree;       // only what must stay free is left
        await Refused(8);
        s.Disk.Left = Inbox.KeepFree + 10;       // too little for this picture
        await Refused(8);
        Assert.Equal(0, await s.Count("select count(*) from assets"));
        Assert.Empty(s.InboxFiles());

        s.Disk.Left = 1L << 42;
        await AlbumKit.UploadAsync(s, s.Member, 8, "one.png");
        await s.Db.ExecuteAsync("insert into instance_settings (key, value) values ($1, '1'::jsonb)", PhotoLimits.InboxGbKey);
        await s.Db.ExecuteAsync("update assets set bytes = $1", 1024L * 1024 * 1024);       // one gigabyte waits: the limit of 1 GB is reached
        await Refused(9);
        Assert.Equal(1, await s.Count("select count(*) from assets"));
    }

    [Fact]
    public async Task A_delete_while_the_drive_sleeps_is_made_up_when_it_answers_and_a_picture_uploaded_again_is_there_afterwards()
    {
        await using var s = await StartAsync(TimeSpan.FromMilliseconds(300));
        var owner = s.Member;
        var gone = await AlbumKit.UploadAsync(s, owner, 8, "gone.png");
        var back = await AlbumKit.UploadAsync(s, owner, 9, "back.png");
        await s.SettleAsync();
        Assert.Equal(2, s.TreeFiles().Length);

        s.Tree.Hang = true;
        foreach (var photo in new[] { gone, back })
        {
            await s.Post($"/p/{photo}/trash", owner.Token);
            await s.Post($"/p/{photo}/delete", owner.Token);
        }
        await s.SettleAsync();
        Assert.Equal(0, await s.Count("select count(*) from assets"));
        Assert.Equal(2, await s.Count("select count(*) from tree_deletes"));
        Assert.Equal(2, s.TreeFiles().Length);

        var again = await AlbumKit.UploadAsync(s, owner, 9, "back again.png");
        s.Tree.Hang = false;
        await Task.Delay(200);
        await RetryNowAsync(s);
        await s.Mover.PassAsync(default);
        Assert.Equal(0, await s.Count("select count(*) from tree_deletes"));
        await AssertMovedAsync(s, again, SourceKit.Png(9));
        Assert.Single(s.TreeFiles());
    }

    [Fact]
    public async Task A_copy_in_the_inbox_without_a_row_goes_only_after_a_day()
    {
        await using var s = await StartAsync();
        s.Inbox.Ensure();
        var copy = s.Inbox.PathOf(Guid.CreateVersion7(), "image/png");
        await File.WriteAllBytesAsync(copy, SourceKit.Png(8));       // as between an upload's rename and its commit
        await s.Mover.PassAsync(default);
        Assert.True(File.Exists(copy));
        File.SetLastWriteTimeUtc(copy, DateTime.UtcNow.AddDays(-2));
        await s.Mover.PassAsync(default);
        Assert.False(File.Exists(copy));
    }
}
