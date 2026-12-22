using System.Text.Json.Nodes;
using Base.Service;
using Base.Web;

namespace Photos.Library;

/// <summary>
/// What a tool call changed, kept for its "Undo" (the base hands the undo service only an id) and told to the base for "what my AI did". A page's own call keeps and tells nothing (<c>c.Recording</c>).
/// </summary>
public static class UndoSteps
{
    public static readonly TimeSpan Keep = TimeSpan.FromDays(365);

    /// <summary>Returns the id of the step, or empty for a page.</summary>
    public static async ValueTask<Guid> KeepAsync<TIn>(Call<TIn> c, string kind, JsonObject data, string entity, Guid subject, JsonNode? before, JsonNode? after)
    {
        if (!c.Recording) return Guid.Empty;
        var id = Guid.CreateVersion7();
        await c.Tx.ExecAsync("delete from undo_steps where person = $1 and created < now() - $2", c.Ct, c.UserId, Keep);
        await c.Tx.ExecAsync("insert into undo_steps (id, person, kind, data) values ($1, $2, $3, $4::jsonb)", c.Ct, id, c.UserId, kind, data.ToJsonString());
        c.Changed("update", entity, subject.ToString("D"), before, after);
        return id;
    }

    public static JsonArray List(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode)v)]);
}
