using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Files;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace Photos.Library;

/// <summary>
/// The doors of a photo that are no page (SEC-03; each is on the list <c>BaseAppOptions.RawDoors</c>): the upload of the browser and the two doors of the small pictures (the original is a page, <see cref="OriginalPage"/>). Every one asks the session first, then the permission, and a file door asks <c>visible_assets</c> through
/// <see cref="OpenPhoto"/> before a byte is read; a photo of another person, one in the bin and one that does not exist are one and the same 404.
/// </summary>
public static class PhotoDoors
{
    public const string UploadPath = "/api/photos/upload", TilePattern = "/p/{asset}/tile", ViewPattern = "/p/{asset}/view";
    private const int MaxFilesPerRequest = 20;
    private const long Slack = 256 * 1024;
    public const string TimesField = "times";

    public static void MapPhotoDoors(this IEndpointRouteBuilder app)
    {
        app.MapPost(UploadPath, (Func<HttpContext, Task<IResult>>)UploadAsync).ExcludeFromDescription();
        app.MapGet(TilePattern, (Func<HttpContext, string, Task<IResult>>)((ctx, asset) => DerivedAsync(ctx, asset, DerivedCache.Tile))).ExcludeFromDescription();
        app.MapGet(ViewPattern, (Func<HttpContext, string, Task<IResult>>)((ctx, asset) => DerivedAsync(ctx, asset, DerivedCache.View))).ExcludeFromDescription();
    }

    // ---- the files ----

    // a small grey see-through picture (our own bytes), for a small picture that is gone
    private static readonly byte[] Missing = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAQAAAAECAYAAACp8Z5+AAAAEklEQVR42mNoaGjQQMYMpAsAAI2xGoFjMY2tAAAAAElFTkSuQmCC");

    /// <summary>
    /// The tile or the viewer copy from the cache; when it is gone, a placeholder. A page view starts nothing that would touch a drive: lost small pictures are made again when a person presses for it on "Bildquellen".
    /// </summary>
    private static async Task<IResult> DerivedAsync(HttpContext ctx, string asset, int side) =>
        await FileAnswer.GuardedAsync(ctx, PhotoPermissions.Read, async (scope, caller) =>
        {
            if (!Guid.TryParse(asset, out var id)) return Error.NotFound();
            var found = await scope.Run(ctx.RequestServices.GetRequiredService<OpenPhoto>(), id, ctx.RequestAborted);
            if (!found.Ok) return found.Error!;
            var cache = ctx.RequestServices.GetRequiredService<DerivedCache>();
            var photo = found.Value;
            return cache.Open(photo.Sha256, side, photo.EditJson) is { } stream ? FileAnswer.Stream(stream, "image/webp") : FileAnswer.Stream(new MemoryStream(Missing), "image/png");
        });

    // ---- the upload ----

    private static async Task<IResult> UploadAsync(HttpContext ctx)
    {
        var request = ctx.Request;
        var ct = ctx.RequestAborted;
        var errors = ctx.RequestServices.GetRequiredService<ErrorPages>();
        var wantsJson = request.Headers.Accept.ToString().Contains("application/json", StringComparison.Ordinal);
        ctx.Response.Headers.CacheControl = "no-store";
        // SEC-04 (a) and (b), by headers alone, before the database is asked
        if (!RequestChecks.SameOriginForm(request) || !RequestChecks.FetchSiteOk(request)) { await errors.WriteAsync(ctx, Error.Forbidden("request.refused", "Request refused.")); return Results.Empty; }
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var media) || !media.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)
            || HeaderUtilities.RemoveQuotes(media.Boundary).Value is not { Length: > 0 and <= 70 } boundary)
        { await errors.WriteAsync(ctx, Error.Invalid("invalid", "The form could not be read.")); return Results.Empty; }
        // the session and the permission before any byte of a file
        var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
        scope.Enter();
        scope.SetClient(ctx.RequestServices.GetRequiredService<IClientReader>().Read(ctx));
        var app = ctx.RequestServices.GetRequiredService<AppId>();
        var caller = await scope.ResolveCallerAsync(request.Cookies[Cookies.SessionName(app, request.IsHttps)], ct);
        if (scope.NewSessionToken is { } fresh) ctx.Response.Cookies.Append(Cookies.SessionName(app, request.IsHttps), fresh, Cookies.Options(request, TimeSpan.FromDays(Cookies.SessionDays)));
        if (caller is null) { await errors.WriteAsync(ctx, Error.Unauthorized()); return Results.Empty; }
        if (!scope.Allows(PhotoPermissions.Write)) { await errors.WriteAsync(ctx, Error.Forbidden(), caller); return Results.Empty; }
        var limit = await scope.Run(ctx.RequestServices.GetRequiredService<ReadUploadLimit>(), default, ct);
        if (!limit.Ok) { await errors.WriteAsync(ctx, limit.Error!, caller); return Results.Empty; }
        var maxBytes = limit.Value;
        var makeRoom = ctx.RequestServices.GetRequiredService<MakeInboxRoom>();
        var keeper = ctx.RequestServices.GetRequiredService<InboxKeeper>();
        var bodyCap = maxBytes * MaxFilesPerRequest + Slack;
        if (request.ContentLength > bodyCap) return Answer(ctx, wantsJson, 0, PhotoErrors.Of(PhotoErrors.TooLarge));
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } cap) cap.MaxRequestBodySize = bodyCap;
        request.Body = new LimitedBody(request.Body, bodyCap);
        var inbox = ctx.RequestServices.GetRequiredService<Inbox>();
        var cache = ctx.RequestServices.GetRequiredService<DerivedCache>();
        var upload = ctx.RequestServices.GetRequiredService<UploadPhoto>();

        var stored = 0;
        Error? first = null;
        var tmp = "";
        try
        {
            var reader = new MultipartReader(boundary, request.Body) { HeadersCountLimit = 16, HeadersLengthLimit = 8 * 1024 };
            var tokenSeen = false;
            var files = 0;
            long[] times = [];
            MultipartSection? section;
            while ((section = await reader.ReadNextSectionAsync(ct)) is not null)
            {
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition) || !disposition.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase)) continue;
                var name = HeaderUtilities.RemoveQuotes(disposition.Name).Value;
                // SEC-04 (c): the session's form token is the FIRST part; nothing of a file is read before it is right
                if (!tokenSeen)
                {
                    if (name != RequestChecks.TokenField || !RequestChecks.TokenEquals(await ReadFieldAsync(section, ct), caller.FormToken)) { await errors.WriteAsync(ctx, Error.Forbidden("request.refused", "Request refused."), caller); return Results.Empty; }
                    tokenSeen = true;
                    continue;
                }
                // the browser's times of the chosen files, in the order of the files (UploadPage.js writes them; without script there are none)
                if (name == TimesField) { times = Times(await ReadFieldAsync(section, ct)); continue; }
                if (name != "file" || !(disposition.FileName.HasValue || disposition.FileNameStar.HasValue)) continue;
                if (++files > MaxFilesPerRequest) { first ??= PhotoErrors.Of(PhotoErrors.Failed); break; }
                var shown = HeaderUtilities.RemoveQuotes(disposition.FileNameStar).Value ?? HeaderUtilities.RemoveQuotes(disposition.FileName).Value;
                var made = await scope.Run(makeRoom, Math.Min(maxBytes, request.ContentLength ?? maxBytes), ct);
                if (!made.Ok) { first ??= made.Error; break; }
                keeper.Delete(made.Value);       // after the commit: copies that passed their second read made room
                var room = made.Value.Bytes;
                if (room <= 0) { first ??= PhotoErrors.Of(PhotoErrors.InboxFull); break; }
                var taken = await PhotoIntake.TakeAsync(section.Body, inbox, shown ?? "", Math.Min(maxBytes, room), ct);
                if (!taken.Ok) { first ??= taken.Error!.Code == PhotoErrors.TooLarge && room < maxBytes ? PhotoErrors.Of(PhotoErrors.InboxFull) : taken.Error; continue; }
                tmp = taken.Value.TmpPath;
                // the small pictures are made now, from the copy on the data disk: the page shows the picture whatever the storage drive does
                var draft = taken.Value with { Derived = await cache.MakeAsync(taken.Value.Sha256, tmp, null, null, ct) is null };
                if (files <= times.Length && FileTimes.FromMilliseconds(times[files - 1]) is { } at) draft = draft with { FileTime = at };
                var saved = await scope.Run(upload, draft, ct);
                if (File.Exists(tmp)) File.Delete(tmp);       // moved, or a duplicate: the temporary file is never kept
                tmp = "";
                if (saved.Ok) stored++; else first ??= saved.Error;
            }
            if (!tokenSeen) return Answer(ctx, wantsJson, 0, PhotoErrors.Of(PhotoErrors.None));
            if (stored == 0 && first is null) first = PhotoErrors.Of(PhotoErrors.None);
            return Answer(ctx, wantsJson, stored, first);
        }
        catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge) { return Answer(ctx, wantsJson, stored, PhotoErrors.Of(PhotoErrors.TooLarge)); }
        catch (Exception e) when (e is BadHttpRequestException or InvalidDataException or IOException && !ct.IsCancellationRequested) { return Answer(ctx, wantsJson, stored, PhotoErrors.Of(PhotoErrors.Failed)); }
        finally { if (tmp.Length > 0 && File.Exists(tmp)) File.Delete(tmp); }
    }

    /// <summary>A script gets JSON (status 200 with the count, or the error's status and code); a form without script lands back on the timeline with a hint.</summary>
    private static IResult Answer(HttpContext ctx, bool json, int stored, Error? error)
    {
        if (json) return error is null ? Results.Json(new { ok = true, stored }) : Results.Json(new { ok = false, stored, error = error.Code }, statusCode: stored > 0 ? 200 : error.Status);
        var request = ctx.Request;
        var hint = error is null ? "photos.uploaded" : "photos.err_" + error.Code["photos.".Length..];
        var values = error is null ? new (string Name, int Value)[] { ("n", stored) } : [];
        ctx.Response.Cookies.Append(Cookies.HintName(ctx.RequestServices.GetRequiredService<AppId>(), request.IsHttps), HintCookie.Encode(hint, values, null), Cookies.Options(request, TimeSpan.FromSeconds(30)));
        ctx.Response.StatusCode = StatusCodes.Status303SeeOther;
        ctx.Response.Headers.Location = error is null ? "/" : "/upload";
        return Results.Empty;
    }

    private static long[] Times(string? text) =>
        (text ?? "").Split(',').Take(MaxFilesPerRequest).Select(t => long.TryParse(t, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ms) ? ms : 0).ToArray();

    private static async Task<string?> ReadFieldAsync(MultipartSection section, CancellationToken ct)
    {
        var buffer = new byte[1025];
        var n = 0;
        while (n < buffer.Length)
        {
            var read = await section.Body.ReadAsync(buffer.AsMemory(n), ct);
            if (read == 0) break;
            n += read;
        }
        return n > 1024 ? null : System.Text.Encoding.UTF8.GetString(buffer, 0, n);
    }
}
