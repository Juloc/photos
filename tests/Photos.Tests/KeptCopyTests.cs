using System.Net;
using Photos.Library;

namespace Photos.Tests;

/// <summary>
/// The inbox copy after a move (decision 11): it stays until the tree gave the picture back a second time, a drive that answered from its cache is found out, room is made only from copies that passed such a read, a restart changes nothing;
/// a damaged copy is shown and told once; a copy without a row (a database restored from a backup) is kept and can be taken back; and no page view starts anything that touches a drive.
/// </summary>
public sealed class KeptCopyTests
{
    private static async Task<SourceKit> StartAsync()
    {
        var s = await SourceKit.StartAsync();
        s.Kit.PauseJobs();
        return s;
    }

    private static async Task<(Guid Id, string Path)> MovedAsync(SourceKit s, int side)
    {
        var photo = await AlbumKit.UploadAsync(s, s.Member, side, $"p{side}.png");
        await s.Mover.PassAsync(default);
        return (photo, Path.Combine(s.TreeRoot, await s.One<string>("select path from assets where id = $1", photo)));
    }

    private static bool HasCopy(SourceKit s, Guid photo) => s.Inbox.Find(photo) is not null;

    private static async Task<byte[]> FromTreeAsync(SourceKit s, Guid photo) =>
        await File.ReadAllBytesAsync(Path.Combine(s.TreeRoot, await s.One<string>("select path from assets where id = $1", photo)));

    private static void Spoil(string path, bool gone)
    {
        if (gone) { File.Delete(path); return; }
        var bytes = File.ReadAllBytes(path);
        bytes[^1] ^= 1;
        File.WriteAllBytes(path, bytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_drive_that_gave_the_copy_back_from_its_cache_is_found_out_and_the_picture_is_moved_anew(bool gone)
    {
        await using var s = await StartAsync();
        var (photo, path) = await MovedAsync(s, 8);
        Assert.True(HasCopy(s, photo));
        // an hour later the tree is read again and is right: the copy stays all the same
        await s.AgeCopiesAsync("2 hours");
        await s.Mover.PassAsync(default);
        Assert.Equal(1, await s.Count("select count(*) from assets where checked_at is not null"));
        Assert.True(HasCopy(s, photo));

        // the disk never took it: what was read before came from a cache
        Spoil(path, gone);
        await s.AgeCopiesAsync("3 days");
        Assert.True(await s.Mover.PassAsync(default));       // back into the inbox, more to do
        Assert.Equal(1, await s.Count("select count(*) from assets where inbox_since is not null and path is null and kept_since is null and checked_at is null"));
        Assert.Equal(gone ? "missing" : "differs", await s.One<string>("select found from tree_rereads where asset = $1", photo));
        Assert.Equal(SourceKit.Png(8), await (await s.Get($"/p/{photo}/original", s.Member.Token)).Content.ReadAsByteArrayAsync());

        await s.Mover.PassAsync(default);
        Assert.Equal(SourceKit.Png(8), await FromTreeAsync(s, photo));
        Assert.True(HasCopy(s, photo));
        await s.SecondReadsAsync();
        Assert.False(HasCopy(s, photo));
        Assert.Contains("Noch einmal verschoben", await s.Text("/sources", s.Admin.Token));
    }

    [Fact]
    public async Task A_copy_stays_three_days_also_over_a_restart_and_a_drive_that_is_not_there_proves_nothing()
    {
        await using var s = await StartAsync();
        var (photo, path) = await MovedAsync(s, 8);
        await s.AgeCopiesAsync("2 days");
        await s.Mover.PassAsync(default);
        Assert.True(HasCopy(s, photo));

        await s.Kit.RestartAsync();
        s.Kit.PauseJobs();
        Assert.True(HasCopy(s, photo));
        Assert.Equal(1, await s.Count("select count(*) from assets where kept_since is not null and checked_at is not null"));

        // four days: but the drive is not mounted
        Directory.Move(s.TreeRoot, s.TreeRoot + ".away");
        Directory.CreateDirectory(s.TreeRoot);
        await s.AgeCopiesAsync("2 days");
        await s.Mover.PassAsync(default);
        Assert.True(HasCopy(s, photo));
        Assert.Equal(0, await s.Count("select count(*) from tree_rereads"));
        Assert.Equal(1, await s.Count("select count(*) from assets where path is not null"));

        Directory.Delete(s.TreeRoot);
        Directory.Move(s.TreeRoot + ".away", s.TreeRoot);
        await s.Db.ExecuteAsync("update originals_tree set next_try = null");
        await s.Mover.PassAsync(default);
        Assert.False(HasCopy(s, photo));
        Assert.Equal(SourceKit.Png(8), await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task Kept_copies_count_to_the_limit_and_only_one_that_passed_a_second_read_goes_early()
    {
        await using var s = await StartAsync();
        var (checkedOne, _) = await MovedAsync(s, 2000);
        var (other, _) = await MovedAsync(s, 2001);
        s.Disk.Left = Inbox.KeepFree;       // nothing but what must stay free
        Assert.Equal(HttpStatusCode.Conflict, (await AlbumKit.TryUploadAsync(s, s.Member, 8, "x.png")).StatusCode);
        Assert.True(HasCopy(s, checkedOne) && HasCopy(s, other));       // neither has had a second read: neither goes

        await s.Db.ExecuteAsync("update assets set kept_since = kept_since - interval '2 hours' where id = $1", checkedOne);
        await s.Mover.PassAsync(default);
        var small = await AlbumKit.UploadAsync(s, s.Member, 8, "small.png");
        Assert.False(HasCopy(s, checkedOne));
        Assert.True(HasCopy(s, other));
        Assert.True(HasCopy(s, small));

        // the limit of the inbox counts what is kept, too
        s.Disk.Left = 1L << 42;
        await s.Db.ExecuteAsync("insert into instance_settings (key, value) values ($1, '1'::jsonb)", PhotoLimits.InboxGbKey);
        await s.Db.ExecuteAsync("update assets set bytes = $2 where id = $1", other, 1024L * 1024 * 1024);
        Assert.Equal(HttpStatusCode.Conflict, (await AlbumKit.TryUploadAsync(s, s.Member, 9, "y.png")).StatusCode);
        Assert.True(HasCopy(s, other));
    }

    [Fact]
    public async Task A_damaged_or_missing_copy_is_shown_with_its_name_and_the_administrators_are_told_once()
    {
        await using var s = await StartAsync();
        var bad = await AlbumKit.UploadAsync(s, s.Member, 8, "broken-copy.png");
        var lost = await AlbumKit.UploadAsync(s, s.Member, 9, "lost-copy.png");
        await File.WriteAllBytesAsync(s.Inbox.PathOf(bad, "image/png"), [1, 2, 3]);
        File.Delete(s.Inbox.PathOf(lost, "image/png"));
        async Task<int> Told() => await s.Count("select count(*) from notifications where kind = 'photos.copy_problem'");

        await s.Mover.PassAsync(default);
        Assert.Equal(1, await Told());
        Assert.Equal(1, await s.Count("select count(*) from notifications where user_id = $1", s.Admin.Id));
        for (var i = 0; i < 3; i++) await s.Mover.PassAsync(default);
        Assert.Equal(1, await Told());       // once, not at every look

        foreach (var session in new[] { s.Admin.Token, s.Member.Token })
        {
            var page = await s.Text("/sources", session);
            Assert.Contains("fehlt oder beschädigt ist: 2", page);
            Assert.Contains("broken-copy.png", page);
            Assert.Contains("lost-copy.png", page);
        }
        var other = await s.Kit.AddPersonAsync("Other", "member");
        Assert.DoesNotContain("broken-copy.png", await s.Text("/sources", other.Token));
    }

    [Fact]
    public async Task A_database_restored_to_before_an_upload_keeps_the_picture_and_brings_it_back()
    {
        await using var s = await StartAsync();
        await AlbumKit.UploadAsync(s, s.Member, 8, "moved.png");
        await MovedAsync(s, 7);       // both go into the tree here
        await AlbumKit.UploadAsync(s, s.Member, 9, "still-waiting.png");
        async Task RestoreAsync()
        {
            await s.Db.ExecuteAsync("delete from library_items");
            await s.Db.ExecuteAsync("delete from assets");
            foreach (var file in s.InboxFiles()) File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-2));
        }
        await RestoreAsync();
        await s.Mover.PassAsync(default);
        Assert.Equal(3, s.InboxFiles().Length);       // moved and still kept, and waiting: none is thrown away
        Assert.Equal(3, await s.Count("select count(*) from inbox_orphans where not done"));
        Assert.Contains("ohne Eintrag", await s.Text("/sources", s.Admin.Token));
        Assert.DoesNotContain("ohne Eintrag", await s.Text("/sources", s.Member.Token));
        await s.Db.ExecuteAsync("update inbox_orphans set seen = seen - interval '29 days'");
        await s.Mover.PassAsync(default);
        Assert.Equal(3, s.InboxFiles().Length);

        Assert.Equal(HttpStatusCode.Forbidden, (await s.Post("/sources/recover", s.Member.Token, ("person", s.Member.Id.ToString()))).StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await s.Post("/sources/recover", s.Admin.Token, ("person", s.Member.Id.ToString()))).StatusCode);
        await s.SettleAsync();
        Assert.Equal(3, await s.Count("select count(*) from library_items where person = $1", s.Member.Id));
        Assert.Equal(0, await s.Count("select count(*) from inbox_orphans"));
        foreach (var side in new[] { 7, 8, 9 })
        {
            var photo = await s.One<Guid>("select id from assets where bytes = $1 and sha256 = $2", (long)SourceKit.Png(side).Length, System.Security.Cryptography.SHA256.HashData(SourceKit.Png(side)));
            Assert.Equal(SourceKit.Png(side), await (await s.Get($"/p/{photo}/original", s.Member.Token)).Content.ReadAsByteArrayAsync());
            Assert.Equal(SourceKit.Png(side), await FromTreeAsync(s, photo));
        }
        Assert.Equal(3, s.TreeFiles().Length);       // the files that were there are taken over

        // one that nobody takes back goes after 30 days
        await RestoreAsync();
        await s.Mover.PassAsync(default);
        await s.Db.ExecuteAsync("update inbox_orphans set seen = seen - interval '31 days'");
        await s.Mover.PassAsync(default);
        Assert.Empty(s.InboxFiles());
    }

    [Fact]
    public async Task With_an_empty_cache_no_page_view_queues_anything_or_touches_a_drive_and_a_button_makes_them_again()
    {
        await using var s = await StartAsync();
        var me = s.Member;
        var (uploaded, _) = await MovedAsync(s, 8);
        s.Put("Pictures/far.png", SourceKit.Png(10));
        var source = await s.AddAsync("Pictures", me.Id);
        await s.ReadAsync(source);
        var far = await s.AssetAt(source, "far.png");
        var album = await AlbumKit.AlbumAsync(s, me, "Trip", uploaded, far);
        await s.SecondReadsAsync();
        await s.SettleAsync();
        var cache = Path.Combine(s.Kit.DataDir, "cache");
        Directory.Delete(cache, recursive: true);
        var (jobs, tree, drive) = (await s.Count("select count(*) from jobs where state = 'waiting'"), s.Tree.Calls, s.Fs.Calls);

        foreach (var path in new[] { "/", "/albums", $"/albums/{album}", $"/p/{uploaded}", $"/p/{far}", "/favourites", "/sources" })
            Assert.Equal(HttpStatusCode.OK, (await s.Get(path, me.Token)).StatusCode);
        foreach (var photo in new[] { uploaded, far })
            foreach (var side in new[] { "tile", "view" })
            {
                var answer = await s.Get($"/p/{photo}/{side}", me.Token);
                Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
                Assert.Equal("image/png", answer.Content.Headers.ContentType?.MediaType);       // the placeholder
            }
        Assert.Equal(jobs, await s.Count("select count(*) from jobs where state = 'waiting'"));
        Assert.Equal(0, await s.Count("select count(*) from jobs where kind in ('rebuild', 'derive')"));
        Assert.Equal((tree, drive), (s.Tree.Calls, s.Fs.Calls));

        Assert.Equal(HttpStatusCode.SeeOther, (await s.Post("/sources/rebuild", me.Token)).StatusCode);
        await s.SettleAsync();
        Assert.Equal("image/webp", (await s.Get($"/p/{uploaded}/tile", me.Token)).Content.Headers.ContentType?.MediaType);
        Assert.Equal(2, s.DerivedFiles());       // the folder's picture comes back with "read now"
        await s.ReadAsync(source);
        Assert.Equal(4, s.DerivedFiles());
    }

    [Theory]
    [InlineData("36 20 0:50 / /originals rw - nfs4 server:/share rw\n", "Netzlaufwerk (nfs4)")]
    [InlineData("36 20 0:50 / /originals rw shared:1 - cifs //server/share rw\n", "Netzlaufwerk (cifs)")]
    [InlineData("36 20 8:2 / /originals rw - ext4 /dev/sdb1 rw\n", "eigenen Platte dieses Servers (ext4)")]
    [InlineData("", "eigenen Platte dieses Servers (overlay)")]
    public async Task The_sources_page_says_on_which_kind_of_disk_the_originals_lie_without_touching_the_folder(string mount, string words)
    {
        await using var s = await StartAsync();
        s.Mounts = "20 1 0:30 / / rw - overlay overlay rw\n" + mount;
        // the tree was never looked for: the line is about where it is looked for first
        var places = (OriginalsRoot)s.Kit.App.Services.GetService(typeof(OriginalsRoot))!;
        s.Mounts = s.Mounts.Replace("/originals", places.MountPath, StringComparison.Ordinal);
        Assert.Contains(words, await s.Text("/sources", s.Member.Token));
        Assert.Equal(0, s.Tree.Calls);
    }

    [Fact]
    public void The_longest_mount_point_that_holds_the_path_counts()
    {
        var table = new MountTable(() => "1 0 8:1 / / rw - ext4 a rw\n2 1 0:2 / /data rw - nfs b rw\n3 1 0:3 / /data/my\\040pictures rw - ext4 c rw\n4 1 0:4 / /database rw - cifs d rw\n");
        Assert.Equal((true, "nfs"), table.KindOf("/data/originals"));
        Assert.Equal((false, "ext4"), table.KindOf("/data/my pictures/x"));
        Assert.Equal((false, "ext4"), table.KindOf("/datax"));
        Assert.Null(new MountTable(() => null).KindOf("/data"));
    }
}
