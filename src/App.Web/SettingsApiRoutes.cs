using System.Globalization;
using System.Linq.Expressions;

using App.Shared.RCL;
using App.Shared.RCL.Models;
using App.Web.Auth;
using App.Web.Data;
using App.Web.Services;

using Microsoft.EntityFrameworkCore;

namespace App.Web;

internal static class SettingsApiRoutes
{
    internal static void MapSettingsApi(this IEndpointRouteBuilder endpoints)
    {
        var settingsApi = endpoints.MapGroup("/api/settings")
            .DisableAntiforgery()
            .RequireAuthorization("BoardOrJwt")
            .RequireRateLimiting("api");

        settingsApi.MapNotificationSettingsEndpoints();
        settingsApi.MapPreferencesSettingsEndpoints();
    }

    private static void MapNotificationSettingsEndpoints(this IEndpointRouteBuilder settingsApi)
    {
        var endpoint = new SettingsEndpoint<NotificationSettings>(
            u => new SettingsRow<NotificationSettings>(u.NotificationSettings, u.NotificationSettingsVersion),
            (query, expected) => query.Where(u => u.NotificationSettingsVersion == expected),
            (query, stored, newVersion, cancellationToken) => query.ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(u => u.NotificationSettings, stored)
                    .SetProperty(u => u.NotificationSettingsVersion, newVersion),
                cancellationToken),
            document => document ?? NotificationSettings.CreateDefault(),
            (body, _, _) => body);

        settingsApi.MapGet("/notifications",
            async Task<IResult> (
                CurrentUserId user, ApplicationDbContext db, HttpContext http,
                CancellationToken cancellationToken) =>
                await GetSettingsAsync(user.Value, db, http, endpoint, cancellationToken));

        settingsApi.MapPut("/notifications",
            async Task<IResult> (
                CurrentUserId user, ApplicationDbContext db, BoardChangeNotifier boardChangeNotifier,
                HttpContext http, NotificationSettings body, CancellationToken cancellationToken) =>
                await PutSettingsAsync(
                    user.Value, db, boardChangeNotifier, http, endpoint, body, cancellationToken));
    }

    private static void MapPreferencesSettingsEndpoints(this IEndpointRouteBuilder settingsApi)
    {
        var endpoint = new SettingsEndpoint<UserPreferences>(
            u => new SettingsRow<UserPreferences>(u.UserPreferences, u.UserPreferencesVersion),
            (query, expected) => query.Where(u => u.UserPreferencesVersion == expected),
            (query, stored, newVersion, cancellationToken) => query.ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(u => u.UserPreferences, stored)
                    .SetProperty(u => u.UserPreferencesVersion, newVersion),
                cancellationToken),
            AiPreferencesPrivacy.MaskForClient,
            (body, current, http) =>
            {
                body.DisplayName = string.IsNullOrWhiteSpace(body.DisplayName)
                    ? null
                    : ZalgoSanitizer.Sanitize(body.DisplayName.Trim());
                var apiKeyProtector = http.RequestServices.GetRequiredService<AiApiKeyProtector>();
                return AiPreferencesPrivacy.ApplyWrite(body, current, apiKeyProtector);
            });

        settingsApi.MapGet("/preferences",
            async Task<IResult> (
                CurrentUserId user, ApplicationDbContext db, HttpContext http,
                CancellationToken cancellationToken) =>
                await GetSettingsAsync(user.Value, db, http, endpoint, cancellationToken));

        settingsApi.MapPut("/preferences",
            async Task<IResult> (
                CurrentUserId user, ApplicationDbContext db, BoardChangeNotifier boardChangeNotifier,
                HttpContext http, UserPreferences body, CancellationToken cancellationToken) =>
                await PutSettingsAsync(
                    user.Value, db, boardChangeNotifier, http, endpoint, body, cancellationToken));
    }

    private static async Task<IResult> GetSettingsAsync<TDocument>(
        Guid userId,
        ApplicationDbContext db,
        HttpContext http,
        SettingsEndpoint<TDocument> endpoint,
        CancellationToken cancellationToken)
        where TDocument : class
    {
        var row = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(endpoint.Projection)
            .FirstOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return Results.NotFound();
        }

        http.Response.Headers.ETag = SettingsETag.Format(row.Version);
        return Results.Ok(endpoint.FormatResponse(row.Document));
    }

    private static async Task<IResult> PutSettingsAsync<TDocument>(
        Guid userId,
        ApplicationDbContext db,
        BoardChangeNotifier boardChangeNotifier,
        HttpContext http,
        SettingsEndpoint<TDocument> endpoint,
        TDocument body,
        CancellationToken cancellationToken)
        where TDocument : class
    {
        var current = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(endpoint.Projection)
            .FirstOrDefaultAsync(cancellationToken);
        if (current is null)
        {
            return Results.NotFound();
        }

        var hasPrecondition = SettingsETag.TryReadIfMatch(http.Request, out var expected);
        if (hasPrecondition && current.Version != expected)
        {
            return await ConflictAsync(userId, db, http, endpoint, cancellationToken);
        }

        var stored = endpoint.PrepareWrite(body, current.Document, http);
        var newVersion = Guid.NewGuid();
        var query = db.Users.Where(u => u.Id == userId);
        if (hasPrecondition)
        {
            query = endpoint.WithVersion(query, expected);
        }

        var updated = await endpoint.UpdateAsync(query, stored, newVersion, cancellationToken);
        if (updated == 0)
        {
            return await ConflictAsync(userId, db, http, endpoint, cancellationToken);
        }

        http.Response.Headers.ETag = SettingsETag.Format(newVersion);
        await boardChangeNotifier.NotifyBoardChangedAsync(userId, cancellationToken);
        return Results.Ok(endpoint.FormatResponse(stored));
    }

    private static async Task<IResult> ConflictAsync<TDocument>(
        Guid userId,
        ApplicationDbContext db,
        HttpContext http,
        SettingsEndpoint<TDocument> endpoint,
        CancellationToken cancellationToken)
        where TDocument : class
    {
        var server = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(endpoint.Projection)
            .FirstOrDefaultAsync(cancellationToken);
        if (server is null)
        {
            return Results.NotFound();
        }

        http.Response.Headers.ETag = SettingsETag.Format(server.Version);
        return Results.Conflict(endpoint.FormatResponse(server.Document));
    }

    private sealed record SettingsEndpoint<TDocument>(
        Expression<Func<ApplicationUser, SettingsRow<TDocument>>> Projection,
        Func<IQueryable<ApplicationUser>, Guid, IQueryable<ApplicationUser>> WithVersion,
        Func<IQueryable<ApplicationUser>, TDocument, Guid, CancellationToken, Task<int>> UpdateAsync,
        Func<TDocument?, TDocument> FormatResponse,
        Func<TDocument, TDocument?, HttpContext, TDocument> PrepareWrite)
        where TDocument : class;

    private sealed record SettingsRow<TDocument>(TDocument? Document, Guid Version)
        where TDocument : class;
}

internal static class SettingsETag
{
    internal static string Format(Guid version) =>
        "\"" + version.ToString("D", CultureInfo.InvariantCulture) + "\"";

    internal static bool TryReadIfMatch(HttpRequest request, out Guid version)
    {
        version = Guid.Empty;
        var raw = request.Headers.IfMatch.ToString();
        if (string.IsNullOrWhiteSpace(raw) || string.Equals(raw.Trim(), "*", StringComparison.Ordinal))
        {
            return false;
        }

        var first = raw.Split(',', 2)[0].Trim().Trim('"');
        return Guid.TryParse(first, out version);
    }
}
