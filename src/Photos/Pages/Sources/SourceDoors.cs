using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;

namespace Photos.Sources;

/// <summary>The door the progress panel asks for news of a run (SEC-03, on the list <c>BaseAppOptions.RawDoors</c>): the session first, then whether this person may see the run; another one is 404.</summary>
public static class SourceDoors
{
    public const string RunPattern = "/api/photos/source-runs/{run}";

    public static void MapSourceDoors(this IEndpointRouteBuilder app) => app.MapGet(RunPattern, (Func<HttpContext, string, Task>)RunAsync).ExcludeFromDescription();

    private static async Task RunAsync(HttpContext ctx, string run)
    {
        var errors = ctx.RequestServices.GetRequiredService<ErrorPages>();
        ctx.Response.Headers.CacheControl = "no-store";
        var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
        scope.Enter();
        scope.SetClient(ctx.RequestServices.GetRequiredService<IClientReader>().Read(ctx));
        var app = ctx.RequestServices.GetRequiredService<AppId>();
        var caller = await scope.ResolveCallerAsync(ctx.Request.Cookies[Cookies.SessionName(app, ctx.Request.IsHttps)], ctx.RequestAborted);
        if (scope.NewSessionToken is { } fresh) ctx.Response.Cookies.Append(Cookies.SessionName(app, ctx.Request.IsHttps), fresh, Cookies.Options(ctx.Request, TimeSpan.FromDays(Cookies.SessionDays)));
        if (caller is null) { await errors.WriteAsync(ctx, Error.Unauthorized()); return; }
        if (!long.TryParse(run, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id)) { await errors.WriteAsync(ctx, Error.NotFound(), caller); return; }
        var may = await scope.Run(ctx.RequestServices.GetRequiredService<CheckSourceRun>(), id, ctx.RequestAborted);
        if (!may.Ok) { await errors.WriteAsync(ctx, may.Error!, caller); return; }
        await scope.Sql.ReleaseAsync();       // the answer may wait for news: no connection of the request is held for it
        await ctx.RequestServices.GetRequiredService<JobRuns>().WriteAnswerAsync(ctx, id);
    }
}
