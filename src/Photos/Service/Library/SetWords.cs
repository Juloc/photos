using System.Text.Json.Nodes;
using Base.Core;
using Base.Service;
using Base.Web;

namespace Photos.Library;

/// <summary>Adds words to and takes words from the caller's own live pictures; the same word in another case is the same word. A picture that is not theirs or in the bin is 404 and nothing changes.</summary>
[Tool]
public sealed class SetTags : Service<TagsInput, Changed>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write) { Undo = typeof(UndoChange) };

    protected override Error? Validate(TagsInput input)
    {
        var v = new Validator();
        Inputs.Photos(v, "photos", input.Photos, Albums.AlbumLimits.MaxPerCall);
        foreach (var (field, list) in new[] { ("add", input.Add), ("remove", input.Remove) })
            if (list is { Length: > Albums.AlbumLimits.MaxTags } || (list ?? []).Any(t => Inputs.Tag(t) is null)) v.Fail(field, Validator.NotValid);
        if (input.Add is not { Length: > 0 } && input.Remove is not { Length: > 0 }) v.Fail("add", Validator.Required);
        return v.Error;
    }

    protected override async ValueTask<Result<Changed>> Run(Call<TagsInput> c)
    {
        var photos = c.In.Photos.Distinct().ToArray();
        var rows = await c.Tx.QueryAsync("select id, tags from library_items where person = $1 and asset = any($2) and deleted_at is null for update",
            static r => (Item: r.GetGuid(0), Tags: r.GetFieldValue<string[]>(1)), c.Ct, c.UserId, photos);
        if (rows.Count != photos.Length) return Error.NotFound();
        var add = (c.In.Add ?? []).Select(t => Inputs.Tag(t)!).ToArray();
        var remove = (c.In.Remove ?? []).Select(t => Inputs.Tag(t)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var old = new JsonArray();
        var changed = 0;
        foreach (var (item, tags) in rows)
        {
            var next = tags.Where(t => !remove.Contains(t)).Concat(add).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (next.SequenceEqual(tags)) continue;
            if (next.Length > Albums.AlbumLimits.MaxTags) return PhotoErrors.Refused(PhotoErrors.TooManyTags);
            await c.Tx.ExecAsync("update library_items set tags = $3 where person = $1 and id = $2", c.Ct, c.UserId, item, next);
            old.Add(new JsonObject { ["item"] = item.ToString(), ["tags"] = UndoSteps.List(tags) });
            changed++;
        }
        if (changed == 0) return c.Recording ? PhotoErrors.Refused(PhotoErrors.Unchanged) : new Changed(Guid.Empty, 0);
        var step = await UndoSteps.KeepAsync(c, "tags", new JsonObject { ["items"] = old }, "photo", photos[0],
            new JsonObject { ["photos"] = changed }, new JsonObject { ["add"] = UndoSteps.List(add), ["remove"] = UndoSteps.List(remove) });
        return new Changed(step, changed);
    }
}

/// <summary>Sets the text under one of the caller's own live pictures.</summary>
[Tool]
public sealed class SetCaption : Service<CaptionInput, Changed>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write) { Undo = typeof(UndoChange) };

    protected override Error? Validate(CaptionInput input)
    {
        var v = new Validator();
        v.OptionalText("caption", input.Caption, Albums.AlbumLimits.MaxCaption, multiline: true);
        return v.Error;
    }

    protected override async ValueTask<Result<Changed>> Run(Call<CaptionInput> c)
    {
        var rows = await c.Tx.QueryAsync("select id, caption from library_items where person = $1 and asset = $2 and deleted_at is null for update",
            static r => (Item: r.GetGuid(0), Caption: r.GetString(1)), c.Ct, c.UserId, c.In.Photo);
        if (rows.Count != 1) return Error.NotFound();
        var (item, old) = rows[0];
        var next = (c.In.Caption ?? "").Trim();
        if (next == old) return c.Recording ? PhotoErrors.Refused(PhotoErrors.Unchanged) : new Changed(Guid.Empty, 0);
        await c.Tx.ExecAsync("update library_items set caption = $3 where person = $1 and id = $2", c.Ct, c.UserId, item, next);
        var step = await UndoSteps.KeepAsync(c, "caption", new JsonObject { ["item"] = item.ToString(), ["old"] = old }, "photo", c.In.Photo,
            new JsonObject { ["caption"] = old }, new JsonObject { ["caption"] = next });
        return new Changed(step, 1);
    }
}
