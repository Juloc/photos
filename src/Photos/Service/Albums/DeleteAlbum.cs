using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Base.Core;
using Base.Service;
using Base.Web;
using Photos.Library;

namespace Photos.Albums;

/// <summary>Deletes an album of the person; its pictures stay in the library. A delete through the tool door keeps a copy that the person can restore (TOOL-06).</summary>
[Tool]
public sealed class DeleteAlbum : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write) { Danger = Danger.Dangerous, Restore = typeof(RestoreAlbum) };

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        if (await AlbumWrites.OwnAsync(c.Tx, c.UserId, c.In, c.Ct) is not { } album) return Error.NotFound();
        if (c.Recording)
        {
            // short entries: the archive of the base takes a row of at most 256 kB
            var items = await c.Tx.QueryAsync("select item, added_by, position, extract(epoch from added_at)::bigint from album_items where album = $1 order by position",
                r => string.Create(CultureInfo.InvariantCulture, $"{r.GetGuid(0):N}|{r.GetInt32(2)}|{r.GetInt64(3)}|{(r.GetGuid(1) == c.UserId ? "" : r.GetGuid(1).ToString("N"))}"), c.Ct, c.In);
            var members = await c.Tx.QueryAsync("select person, role from album_members where album = $1", static r => $"{r.GetGuid(0):N}|{r.GetString(1)}", c.Ct, c.In);
            c.Archive("album", c.In.ToString("D"), new JsonObject
            {
                ["title"] = album.Title, ["sort"] = album.Sort, ["cover"] = album.Cover?.ToString(), ["items"] = UndoSteps.List(items), ["members"] = UndoSteps.List(members),
            });
        }
        await c.Tx.ExecAsync("delete from albums where id = $2 and owner = $1", c.Ct, c.UserId, c.In);
        return new None();
    }
}

/// <summary>Puts back an album that a tool call deleted, for the person who had it: its pictures that still are in a library, and its members that still have an account.</summary>
[NoTool("an AI never restores for itself (TOOL-06)")]
public sealed class RestoreAlbum : Service<AiArchived, None>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write);

    protected override async ValueTask<Result<None>> Run(Call<AiArchived> c)
    {
        if (c.In.Entity != "album" || !Guid.TryParse(c.In.Id, out var id)) return Error.NotFound();
        using var row = JsonDocument.Parse(c.In.Json);
        var root = row.RootElement;
        if (await c.Tx.ExecAsync("insert into albums (id, owner, title, sort) values ($1, $2, $3, $4) on conflict (id) do nothing", c.Ct, id, c.UserId,
                root.GetProperty("title").GetString(), root.GetProperty("sort").GetString()) != 1) return PhotoErrors.Refused(PhotoErrors.UndoStale);
        foreach (var entry in root.GetProperty("items").EnumerateArray())
        {
            var parts = entry.GetString()!.Split('|');
            await c.Tx.ExecAsync("""
                insert into album_items (album, item, added_by, position, added_at)
                select $1, li.id, $3, $4, to_timestamp($5) from library_items li where li.id = $2 and exists (select 1 from users where id = $3)
                on conflict do nothing
                """, c.Ct, id, Guid.ParseExact(parts[0], "N"), parts[3].Length == 0 ? c.UserId : Guid.ParseExact(parts[3], "N"),
                int.Parse(parts[1], CultureInfo.InvariantCulture), (double)long.Parse(parts[2], CultureInfo.InvariantCulture));
        }
        foreach (var entry in root.GetProperty("members").EnumerateArray())
        {
            var parts = entry.GetString()!.Split('|');
            await c.Tx.ExecAsync("insert into album_members (album, person, role) select $1, id, $3 from users where id = $2 on conflict do nothing", c.Ct, id, Guid.ParseExact(parts[0], "N"), parts[1]);
        }
        if (root.GetProperty("cover").GetString() is { } cover)
            await c.Tx.ExecAsync("update albums set cover = (select id from library_items where id = $3) where id = $2 and owner = $1", c.Ct, c.UserId, id, Guid.Parse(cover));
        return new None();
    }
}
