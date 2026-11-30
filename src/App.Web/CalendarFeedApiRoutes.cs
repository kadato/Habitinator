using App.Shared.RCL.Models;
using App.Web.Auth;
using App.Web.Services;

namespace App.Web;

internal static class CalendarFeedApiRoutes
{
    internal static void MapCalendarFeedApi(this WebApplication app)
    {
        var api = app.MapGroup("/api/calendar-feed")
            .DisableAntiforgery()
            .RequireAuthorization("BoardOrJwt")
            .RequireRateLimiting("api");

        api.MapGet("/",
            async (CurrentUserId user, ICalendarFeedService feeds, CancellationToken cancellationToken) =>
                Results.Json(await feeds.GetStatusAsync(user.Value, cancellationToken)));

        api.MapPost("/",
            async (HttpRequest request, CurrentUserId user, ICalendarFeedService feeds,
                CancellationToken cancellationToken) =>
            {
                var created = await feeds.CreateAsync(user.Value, cancellationToken);
                return Results.Json(new
                {
                    url = BuildFeedUrl(request, created.Token),
                    createdAtUtc = created.Status.CreatedAtUtc
                });
            });

        api.MapDelete("/",
            async (CurrentUserId user, ICalendarFeedService feeds, CancellationToken cancellationToken) =>
                await feeds.RevokeAsync(user.Value, cancellationToken)
                    ? Results.NoContent()
                    : Results.NotFound());

        app.MapGet("/calendar/{token}.ics",
                async (string token, HttpRequest request, ICalendarFeedService feeds,
                    BoardPersistenceService boards, CancellationToken cancellationToken) =>
                {
                    var userId = await feeds.ResolveUserIdAsync(token, cancellationToken);
                    if (userId is null)
                    {
                        return Results.NotFound();
                    }

                    var snapshot = await boards.GetSnapshotAsync(userId.Value, cancellationToken);
                    var today = await boards.TodayAsync(userId.Value, cancellationToken);
                    var calendar = CalendarExport.Build(snapshot, today);

                    request.HttpContext.Response.Headers.CacheControl = "private, max-age=300";
                    request.HttpContext.Response.Headers["X-Robots-Tag"] = "noindex";
                    return Results.Text(calendar, "text/calendar; charset=utf-8");
                })
            .AllowAnonymous()
            .DisableAntiforgery()
            .RequireRateLimiting("calendar-feed");
    }

    private static string BuildFeedUrl(HttpRequest request, string token)
    {
        var pathBase = request.PathBase.HasValue ? request.PathBase.Value : string.Empty;
        return $"{request.Scheme}://{request.Host}{pathBase}/calendar/{token}.ics";
    }
}
