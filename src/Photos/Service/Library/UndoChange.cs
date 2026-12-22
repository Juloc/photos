using System.Text.Json;
using Base.Core;
using Base.Service;
using Base.Web;

namespace Photos.Library;

/// <summary>
/// The "Undo" of a change an AI made (<see cref="UndoSteps"/>): it works once, from the id of the step alone, as the person whose change it was (another person's step is 404). It puts back only what is still as the change left it;
/// an album that was changed since it was made is not deleted by an undo. Pictures are never removed by it.
/// </summary>
[Tool]
public sealed class UndoChange : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write);

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        var rows = await c.Tx.QueryAsync("delete from undo_steps where id = $1 and person = $2 returning kind, data::text", static r => (Kind: r.GetString(0), Data: r.GetString(1)), c.Ct, c.In, c.UserId);
        if (rows.Count != 1) return Error.NotFound();
        using var doc = JsonDocument.Parse(rows[0].Data);
        var data = doc.RootElement;
        switch (rows[0].Kind)
        {
            case "favourite":
                await c.Tx.ExecAsync("update library_items set favourite = $3 where person = $1 and id = any($2)", c.Ct, c.UserId, Ids(data), data.GetProperty("old").GetBoolean());
                break;
            case "tags":
                foreach (var one in data.GetProperty("items").EnumerateArray())
                    await c.Tx.ExecAsync("update library_items set tags = $3 where person = $1 and id = $2", c.Ct, c.UserId, Id(one, "item"), one.GetProperty("tags").EnumerateArray().Select(t => t.GetString()!).ToArray());
                break;
            case "caption":
                await c.Tx.ExecAsync("update library_items set caption = $3 where person = $1 and id = $2", c.Ct, c.UserId, Id(data, "item"), data.GetProperty("old").GetString());
                break;
            case "bin":
                await c.Tx.ExecAsync("update library_items set deleted_at = null where person = $1 and id = any($2) and hidden_at is null and removed_at is null and deleted_at = $3::text::timestamptz", c.Ct, c.UserId, Ids(data), data.GetProperty("at").GetString());
                break;
            case "restore":
                foreach (var one in data.GetProperty("items").EnumerateArray())
                    await c.Tx.ExecAsync("update library_items set deleted_at = $3::text::timestamptz where person = $1 and id = $2 and deleted_at is null", c.Ct, c.UserId, Id(one, "item"), one.GetProperty("at").GetString());
                break;
            case "album_create":
                if (await c.Tx.ExecAsync("""
                        delete from albums al where al.id = $2 and al.owner = $1 and al.title = $3
                          and not exists (select 1 from album_items ai where ai.album = al.id and not ai.item = any($4))
                          and not exists (select 1 from album_members m where m.album = al.id)
                        """, c.Ct, c.UserId, Id(data, "album"), data.GetProperty("title").GetString(), Ids(data)) != 1) return PhotoErrors.Refused(PhotoErrors.UndoStale);
                break;
            case "album_rename":
                if (await c.Tx.ExecAsync("update albums set title = $3 where id = $2 and owner = $1 and title = $4", c.Ct, c.UserId, Id(data, "album"), data.GetProperty("old").GetString(), data.GetProperty("new").GetString()) != 1)
                    return PhotoErrors.Refused(PhotoErrors.UndoStale);
                break;
            case "album_add":
                await c.Tx.ExecAsync("delete from album_items ai using albums al where al.id = $2 and al.owner = $1 and ai.album = al.id and ai.item = any($3)", c.Ct, c.UserId, Id(data, "album"), Ids(data));
                break;
            case "album_remove":
                foreach (var one in data.GetProperty("items").EnumerateArray())
                    await c.Tx.ExecAsync("""
                        insert into album_items (album, item, added_by, added_at, position)
                        select al.id, li.id, $4, $5::text::timestamptz, $6 from albums al, library_items li
                        where al.id = $2 and li.id = $3 and (al.owner = $1 or exists (select 1 from album_members m where m.album = al.id and m.person = $1 and m.role = 'add'))
                        on conflict do nothing
                        """, c.Ct, c.UserId, Id(data, "album"), Id(one, "item"), Id(one, "by"), one.GetProperty("at").GetString(), one.GetProperty("place").GetInt32());
                break;
            default:
                return Error.NotFound();
        }
        return new None();
    }

    private static Guid Id(JsonElement e, string name) => Guid.Parse(e.GetProperty(name).GetString()!);

    private static Guid[] Ids(JsonElement e) => [.. e.GetProperty("items").EnumerateArray().Select(i => Guid.Parse(i.GetString()!))];
}
