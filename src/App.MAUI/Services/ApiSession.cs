using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;

using Microsoft.Extensions.Logging;

namespace App.MAUI.Services;

public interface IApiSession : IClientSessionProvider
{
    bool IsReady { get; }

    Task LoadAsync(CancellationToken cancellationToken = default);
    Task SetSessionAsync(LoginResponse response, CancellationToken cancellationToken = default);
    Task ClearSessionAsync(CancellationToken cancellationToken = default);
    Task ClearAuthOnlyAsync(string? reason, CancellationToken cancellationToken = default);
}

public sealed class ApiSession : IApiSession
{
    private readonly MauiBoardHubService _hub;
    private readonly IBoardLocalStoreLifecycle _localBoard;
    private readonly BoardSyncCoordinator _sync;
    private readonly BoardSyncStatus _syncStatus;
    private readonly IAuthTokenStore _store;
    private readonly IUserActivityLogService _activityLog;
    private readonly IActivityEventStore _activityEvents;
    private readonly IActivityStatisticsReader _stats;
    private readonly ILogger<ApiSession> _logger;
    private readonly Lazy<Task> _load;

    public ApiSession( // NOSONAR: DI constructor. The container resolves each dependency, and a wrapper type would only hide the registrations.
        IAuthTokenStore store,
        MauiBoardHubService hub,
        IBoardLocalStoreLifecycle localBoard,
        BoardSyncCoordinator sync,
        BoardSyncStatus syncStatus,
        BoardSyncPausePreference pause,
        IUserActivityLogService activityLog,
        IActivityEventStore activityEvents,
        IActivityStatisticsReader stats,
        ILogger<ApiSession> logger)
    {
        _store = store;
        _hub = hub;
        _localBoard = localBoard;
        _sync = sync;
        _syncStatus = syncStatus;
        _activityLog = activityLog;
        _activityEvents = activityEvents;
        _stats = stats;
        _logger = logger;
        pause.PausedChanged += OnPauseChanged;
        // The layout, the widget, and a notification event all ask for the session at startup.
        // SecureStorage is slow on Android, so they share one load instead of each paying for
        // its own encrypted read.
        _load = new Lazy<Task>(() => LoadCoreAsync(CancellationToken.None));
    }

    public event EventHandler? Changed;

    public bool IsReady { get; private set; }
    public bool IsLoggedIn { get; private set; }
    public string? Email { get; private set; }

    public Task LoadAsync(CancellationToken cancellationToken = default) => _load.Value;

    public Task WaitForReadyAsync(CancellationToken cancellationToken = default) =>
        LoadAsync(cancellationToken);

    private async Task LoadCoreAsync(CancellationToken cancellationToken)
    {
        string? t = null;
        string? e = null;
        try
        {
            t = await _store.GetAccessTokenAsync(cancellationToken);
            // The access token carries the email, so a signed-in start needs one encrypted read.
            // Only fall back to the stored copy when the token has no email claim.
            e = JwtAccessTokenDisplayClaims.TryGetEmail(t);
            if (string.IsNullOrEmpty(e))
            {
                e = await _store.GetEmailAsync(cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A broken keystore must still let the app reach the sign-in page instead of
            // leaving the shell stuck on the loading bar.
            _logger.LogWarning(ex, "Could not read the stored session.");
        }

        IsLoggedIn = !string.IsNullOrEmpty(t);
        Email = e;
        IsReady = true;
        if (IsLoggedIn && JwtAccessTokenDisplayClaims.IsExpired(t))
        {
            _syncStatus.SetProblem(Loc.System["Session expired. Sign in when online. Board changes stay on this device."]);
        }

        OnChanged();

        if (IsLoggedIn)
        {
            StartBackgroundHubAndSync();
        }
    }

    public async Task SetSessionAsync(LoginResponse response, CancellationToken cancellationToken = default)
    {
        await _store.SetAccessTokenAsync(response.AccessToken, cancellationToken);
        await _store.SetEmailAsync(response.Email, cancellationToken);
        IsLoggedIn = true;
        Email = response.Email;
        IsReady = true;
        OnChanged();
        StartBackgroundHubAndSync();
    }

    private void StartBackgroundHubAndSync()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await _hub.EnsureConnectedAsync(CancellationToken.None);
                // The coordinator no longer starts its loop from the constructor.
                _sync.Start();
                _sync.RequestSync();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Background hub connect or board sync failed.");
            }
        });
    }

    private void OnPauseChanged(object? sender, bool paused)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                if (paused)
                {
                    await _hub.DisconnectAsync(CancellationToken.None);
                    _syncStatus.SetProblem(BoardSyncCoordinator.PausedProblemMessage);
                }
                else
                {
                    _syncStatus.SetProblem(null);
                    await _hub.EnsureConnectedAsync(CancellationToken.None);
                    await _sync.SyncNowAsync(CancellationToken.None);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Sync pause change failed.");
            }
        });
    }

    public async Task ClearSessionAsync(CancellationToken cancellationToken = default)
    {
        await _hub.DisconnectAsync(cancellationToken);
        // Clear activity while the session still names the user. The keys are
        // user-scoped, so this removes only this account's data.
        try
        {
            await _activityLog.ClearLocalAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Clearing the local activity queue failed.");
        }

        try
        {
            await _activityEvents.ClearAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Clearing the local activity event log failed.");
        }

        try
        {
            _stats.InvalidateCache();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Clearing the local statistics cache failed.");
        }

        if (_localBoard is LocalFirstBoardDataService localFirst)
        {
            await localFirst.ClearConflictJournalAsync(cancellationToken);
        }

        await _localBoard.ClearAllLocalStateAsync(cancellationToken);
        _syncStatus.ClearSyncState();
        await _store.SetAccessTokenAsync(null, cancellationToken);
        await _store.SetEmailAsync(null, cancellationToken);
        IsLoggedIn = false;
        Email = null;
        OnChanged();
    }

    public async Task ClearAuthOnlyAsync(string? reason, CancellationToken cancellationToken = default)
    {
        await _hub.DisconnectAsync(cancellationToken);
        // The local queue stays so it replays after sign-in. Drop cached stats so a
        // different account cannot read the previous account's server aggregates.
        try
        {
            _stats.InvalidateCache();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Clearing the local statistics cache failed.");
        }

        await _store.SetAccessTokenAsync(null, cancellationToken);
        IsLoggedIn = false;
        // The local mirror and the outbox stay on disk. The client replays them at the next sign in.
        var message = string.IsNullOrWhiteSpace(reason)
            ? Loc.System["Session expired. Sign in again. Board changes stay on this device. They sync after relogin."]
            : reason;
        _syncStatus.SetProblem(message);
        OnChanged();
    }

    private void OnChanged()
    {
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
