using Base.Accounts;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using Photos.Library;

namespace Photos.Tests;

/// <summary>
/// An AI's delete for good can be taken back for 7 days (TOOL-06): the pictures leave the bin at once but keep row and file, the person's "Restore" puts them back into the bin, the nightly purge finishes it after 7 days. A person's own button deletes at once.
/// The tool door only runs a dangerous tool with the hub's approval, so the service is run here as the door runs it: with a journal.
/// </summary>
public sealed class AiDeleteTests
{
    private static async Task<(bool Ok, AiArchived? Archived)> AsAiAsync(SourceKit s, (Guid Id, string Token) person, params Guid[] photos)
    {
        await using var scope = s.Kit.App.Services.CreateAsyncScope();
        var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
        Assert.NotNull(await request.ResolveCallerAsync(person.Token, default));
        var journal = new AiChangeJournal();
        request.NextWrite = new WriteHooks(Journal: journal);
        var done = await request.Run(s.Kit.App.Services.GetRequiredService<DeleteForever>(), new PhotosInput(photos), default);
        return (done.Ok, done.Ok ? Assert.Single(journal.Archives) : null);
    }

    private static async Task<string?> RestoreAsync(SourceKit s, (Guid Id, string Token) person, AiArchived archived)
    {
        await using var scope = s.Kit.App.Services.CreateAsyncScope();
        var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
        Assert.NotNull(await request.ResolveCallerAsync(person.Token, default));
        return (await request.Run(s.Kit.App.Services.GetRequiredService<RestoreDeleted>(), archived, default)).Error?.Code;
    }

    private static Task<int> InBin(SourceKit s) => s.Count("select count(*) from library_items where deleted_at is not null and removed_at is null and hidden_at is null");

    [Fact]
    public async Task The_AIs_delete_leaves_the_bin_keeps_the_file_and_can_be_restored_but_only_by_its_person()
    {
        await using var s = await SourceKit.StartAsync();
        var owner = s.Member;
        var other = await s.Kit.AddPersonAsync("Other", "member");
        var photo = await AlbumKit.UploadAsync(s, owner, 8, "one.png");
        await s.SettleAsync();
        await s.Post($"/p/{photo}/trash", owner.Token);
        Assert.False((await AsAiAsync(s, other, photo)).Ok);       // another person's picture is not found

        var (ok, archived) = await AsAiAsync(s, owner, photo);
        Assert.True(ok);
        Assert.Equal(0, await InBin(s));
        Assert.DoesNotContain(photo.ToString(), await s.Text("/bin", owner.Token));
        Assert.Equal(1, await s.Count("select count(*) from library_items where removed_at is not null"));
        await s.PurgeAsync(TimeSpan.FromDays(6));
        Assert.Equal(1, await s.Count("select count(*) from assets"));       // six days: still here
        Assert.Single(s.TreeFiles());

        Assert.NotNull(await RestoreAsync(s, other, archived!));       // not theirs: nothing comes back
        Assert.Equal(0, await InBin(s));
        Assert.Null(await RestoreAsync(s, owner, archived!));
        Assert.Equal(1, await InBin(s));
        Assert.Contains(photo.ToString(), await s.Text("/bin", owner.Token));
        Assert.NotNull(await RestoreAsync(s, owner, archived!));       // once
    }

    [Fact]
    public async Task After_7_days_the_purge_finishes_the_AIs_delete_and_a_restore_then_says_so()
    {
        await using var s = await SourceKit.StartAsync();
        var owner = s.Member;
        var photo = await AlbumKit.UploadAsync(s, owner, 8, "one.png");
        await s.SettleAsync();
        await s.Post($"/p/{photo}/trash", owner.Token);
        var (ok, archived) = await AsAiAsync(s, owner, photo);
        Assert.True(ok);
        await s.PurgeAsync(TimeSpan.FromDays(7) + TimeSpan.FromMinutes(1));
        Assert.Equal(0, await s.Count("select count(*) from library_items"));
        Assert.Equal(0, await s.Count("select count(*) from assets"));
        Assert.Empty(s.TreeFiles());
        Assert.Equal("photos.gone_for_good", await RestoreAsync(s, owner, archived!));
    }

    [Fact]
    public async Task A_picture_that_was_long_in_the_bin_does_not_go_the_night_it_is_restored()
    {
        await using var s = await SourceKit.StartAsync();
        var owner = s.Member;
        var photo = await AlbumKit.UploadAsync(s, owner, 8, "one.png");
        await s.SettleAsync();
        await s.Post($"/p/{photo}/trash", owner.Token);
        await s.Db.ExecuteAsync("update library_items set deleted_at = now() - interval '29 days'");
        var (ok, archived) = await AsAiAsync(s, owner, photo);
        Assert.True(ok);
        await s.PurgeAsync(TimeSpan.FromDays(2));       // the 30 days are over: what the AI took out is not measured by them
        Assert.Equal(1, await s.Count("select count(*) from library_items"));
        Assert.Null(await RestoreAsync(s, owner, archived!));
        await s.PurgeAsync(TimeSpan.FromDays(3));
        Assert.Equal(1, await InBin(s));
    }

    [Fact]
    public async Task A_persons_own_button_deletes_at_once_and_an_upload_brings_back_what_an_AI_removed()
    {
        await using var s = await SourceKit.StartAsync();
        var owner = s.Member;
        var photo = await AlbumKit.UploadAsync(s, owner, 8, "one.png");
        await s.SettleAsync();
        await s.Post($"/p/{photo}/trash", owner.Token);
        Assert.True((await AsAiAsync(s, owner, photo)).Ok);
        Assert.Equal(photo, await AlbumKit.UploadAsync(s, owner, 8, "again.png"));       // the same bytes: the picture is back in the library
        Assert.Equal(1, await s.Count("select count(*) from library_items where deleted_at is null and removed_at is null"));

        await s.Post($"/p/{photo}/trash", owner.Token);
        await s.Post($"/p/{photo}/delete", owner.Token);
        Assert.Equal(0, await s.Count("select count(*) from library_items"));
    }
}
