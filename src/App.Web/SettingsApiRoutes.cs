using System.Globalization;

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
        settingsApi.MapGet("/notifications",
            async Task<IResult> (
                CurrentUserId user, ApplicationDbContext db, HttpContext http,
                CancellationToken cancellationToken) =>
            {
                var row = await db.Users.AsNoTracking()
                    .Where(u => u.Id == user.Value)
                    .Select(u => new { u.NotificationSettings, u.NotificationSettingsVersion })
                    .FirstOrDefaultAsync(cancellationToken);
                if (row is null)
                {
                    return Results.NotFound();
                }

                http.Response.Headers.ETag = SettingsETag.Format(row.NotificationSettingsVersion);
                return Results.Ok(row.NotificationSettings ?? NotificationSettings.CreateDefault());
            });

        settingsApi.MapPut("/notifications",
            async Task<IResult> (
                CurrentUserId user, ApplicationDbContext db, IBoardChangeNotifier boardChangeNotifier,
                HttpContext http, NotificationSettings body, CancellationToken cancellationToken) =>
            {
                var current = await db.Users.AsNoTracking()
                    .Where(u => u.Id == user.Value)
                    .Select(u => new { u.NotificationSettingsVersion })
                    .FirstOrDefaultAsync(cancellationToken);
                if (current is null)
                {
                    return Results.NotFound();
                }

                var hasPrecondition = SettingsETag.TryReadIfMatch(http.Request, out var expected);
                if (hasPrecondition && current.NotificationSettingsVersion != expected)
                {
                    return await NotificationConflictAsync(user.Value, db, http, cancellationToken);
                }

                var newVersion = Guid.NewGuid();
                var query = db.Users.Where(u => u.Id == user.Value);
                if (hasPrecondition)
                {
                    query = query.Where(u => u.NotificationSettingsVersion == expected);
                }

                var updated = await query.ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(u => u.NotificationSettings, body)
                        .SetProperty(u => u.NotificationSettingsVersion, newVersion),
                    cancellationToken);
                if (updated == 0)
                {
                    return await NotificationConflictAsync(user.Value, db, http, cancellationToken);
                }

                http.Response.Headers.ETag = SettingsETag.Format(newVersion);
                await boardChangeNotifier.NotifyBoardChangedAsync(user.Value, cancellationToken);
                return Results.Ok(body);
            });
    }

    private static void MapPreferencesSettingsEndpoints(this IEndpointRouteBuilder settingsApi)
    {
        settingsApi.MapGet("/preferences",
            async Task<IResult> (
                CurrentUserId user, ApplicationDbContext db, HttpContext http,
                CancellationToken cancellationToken) =>
            {
                var row = await db.Users.AsNoTracking()
                    .Where(u => u.Id == user.Value)
                    .Select(u => new { u.UserPreferences, u.UserPreferencesVersion })
                    .FirstOrDefaultAsync(cancellationToken);
                if (row is null)
                {
                    return Results.NotFound();
                }

                http.Response.Headers.ETag = SettingsETag.Format(row.UserPreferencesVersion);
                return Results.Ok(AiPreferencesPrivacy.MaskForClient(row.UserPreferences));
            });

        settingsApi.MapPut("/preferences",
            async Task<IResult> (
                CurrentUserId user, ApplicationDbContext db, IBoardChangeNotifier boardChangeNotifier,
                AiApiKeyProtector apiKeyProtector, HttpContext http, UserPreferences body,
                CancellationToken cancellationToken) =>
            {
                var current = await db.Users.AsNoTracking()
                    .Where(u => u.Id == user.Value)
                    .Select(u => new { u.UserPreferences, u.UserPreferencesVersion })
                    .FirstOrDefaultAsync(cancellationToken);
                if (current is null)
                {
                    return Results.NotFound();
                }

                var hasPrecondition = SettingsETag.TryReadIfMatch(http.Request, out var expected);
                if (hasPrecondition && current.UserPreferencesVersion != expected)
                {
                    return await PreferencesConflictAsync(user.Value, db, http, cancellationToken);
                }

                body.DisplayName = string.IsNullOrWhiteSpace(body.DisplayName)
                    ? null
                    : ZalgoSanitizer.Sanitize(body.DisplayName.Trim());
                var stored = AiPreferencesPrivacy.ApplyWrite(body, current.UserPreferences, apiKeyProtector);

                var newVersion = Guid.NewGuid();
                var query = db.Users.Where(u => u.Id == user.Value);
                if (hasPrecondition)
                {
                    query = query.Where(u => u.UserPreferencesVersion == expected);
                }

                var updated = await query.ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(u => u.UserPreferences, stored)
                        .SetProperty(u => u.UserPreferencesVersion, newVersion),
                    cancellationToken);
                if (updated == 0)
                {
                    return await PreferencesConflictAsync(user.Value, db, http, cancellationToken);
                }

                http.Response.Headers.ETag = SettingsETag.Format(newVersion);
                await boardChangeNotifier.NotifyBoardChangedAsync(user.Value, cancellationToken);
                return Results.Ok(AiPreferencesPrivacy.MaskForClient(stored));
            });
    }

    private static async Task<IResult> NotificationConflictAsync(
        Guid userId,
        ApplicationDbContext db,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var server = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.NotificationSettings, u.NotificationSettingsVersion })
            .FirstOrDefaultAsync(cancellationToken);
        if (server is null)
        {
            return Results.NotFound();
        }

        http.Response.Headers.ETag = SettingsETag.Format(server.NotificationSettingsVersion);
        return Results.Conflict(server.NotificationSettings ?? NotificationSettings.CreateDefault());
    }

    private static async Task<IResult> PreferencesConflictAsync(
        Guid userId,
        ApplicationDbContext db,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var server = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.UserPreferences, u.UserPreferencesVersion })
            .FirstOrDefaultAsync(cancellationToken);
        if (server is null)
        {
            return Results.NotFound();
        }

        http.Response.Headers.ETag = SettingsETag.Format(server.UserPreferencesVersion);
        return Results.Conflict(AiPreferencesPrivacy.MaskForClient(server.UserPreferences));
    }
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
