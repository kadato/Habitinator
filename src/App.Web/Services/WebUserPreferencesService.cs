using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Auth;
using App.Web.Data;

using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;

namespace App.Web.Services;

public sealed class WebUserPreferencesService(
    AuthenticationStateProvider authenticationStateProvider,
    IDbContextFactory<ApplicationDbContext> dbFactory,
    IBoardChangeNotifier boardChangeNotifier,
    IUserTimeZoneService timeZone,
    AiApiKeyProtector apiKeyProtector,
    ILogger<WebUserPreferencesService> logger) : IUserPreferencesService
{
    private Guid? _cachedUserId;
    private UserPreferences? _cachedPreferences;
    private bool _lastReadFailed;

    public event EventHandler? Changed;

    public async Task<UserPreferences> GetAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var state = await authenticationStateProvider.GetAuthenticationStateAsync();
            var userId = AuthenticatedUserId.TryGet(state.User);
            if (userId is null)
            {
                _cachedUserId = null;
                _cachedPreferences = null;
                _lastReadFailed = false;
                return UserPreferences.CreateDefault();
            }

            if (_cachedUserId == userId && _cachedPreferences is not null)
            {
                return AiPreferencesPrivacy.MaskForClient(_cachedPreferences);
            }

            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            var storedPrefs = await db.Users.AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => u.UserPreferences)
                .FirstOrDefaultAsync(cancellationToken);
            var prefs = storedPrefs ?? UserPreferences.CreateDefault();
            timeZone.SetOverride(prefs.TimeZoneOverrideId);

            _cachedUserId = userId;
            _cachedPreferences = prefs;
            _lastReadFailed = false;
            return AiPreferencesPrivacy.MaskForClient(prefs);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The fallback keeps the UI usable, but a later save must not write
            // these defaults over the user's real preferences.
            _lastReadFailed = true;
            logger.LogWarning(ex, "Could not load user preferences; using defaults.");
            return UserPreferences.CreateDefault();
        }
    }

    public async Task SaveAsync(UserPreferences preferences, CancellationToken cancellationToken = default)
    {
        if (_lastReadFailed)
        {
            throw new InvalidOperationException("Preferences couldn't be loaded. Reopen Settings and try again.");
        }

        var state = await authenticationStateProvider.GetAuthenticationStateAsync();
        var userId = AuthenticatedUserId.TryGet(state.User);
        if (userId is null)
        {
            return;
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (row is null)
        {
            return;
        }

        var saved = AiPreferencesPrivacy.ApplyWrite(preferences, row.UserPreferences, apiKeyProtector);
        row.UserPreferences = saved;
        await db.SaveChangesAsync(cancellationToken);
        _cachedUserId = userId;
        _cachedPreferences = saved;
        if (timeZone is ServerTimeZoneService serverTz)
        {
            serverTz.ClearCachedDayContext();
        }
        timeZone.SetOverride(saved.TimeZoneOverrideId);
        Changed?.Invoke(this, EventArgs.Empty);
        await boardChangeNotifier.NotifyBoardChangedAsync(userId.Value, cancellationToken);
    }
}
