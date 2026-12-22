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
    Task EnterLocalOnlyModeAsync(CancellationToken cancellationToken = default);
    Task ExitLocalOnlyModeAsync(CancellationToken cancellationToken = default);
    Task ClearSessionAsync(CancellationToken cancellationToken = default);
    Task ClearAuthOnlyAsync(string? reason, CancellationToken cancellationToken = default);
}

public sealed class ApiSession : IApiSession, IDisposable
{
    private readonly MauiBoardHubService _hub;
    private readonly IBoardLocalStoreLifecycle _localBoard;
    private readonly BoardSyncCoordinator _sync;
    private readonly BoardSyncStatus _syncStatus;
    private readonly BoardSyncPausePreference _pause;
    private readonly IAuthTokenStore _store;
    private readonly ILocalSettingsStore _localSettings;
    private readonly MauiApiEndpointOptions _apiEndpoint;
    private readonly IUserActivityLogService _activityLog;
    private readonly IActivityEventStore _activityEvents;
    private readonly IActivityStatisticsReader _stats;
    private readonly ILogger<ApiSession> _logger;
    private readonly SemaphoreSlim _clearGate = new(1, 1);
    private readonly Lazy<Task> _load;

    public ApiSession( // NOSONAR: DI constructor. The container resolves each dependency, and a wrapper type would only hide the registrations.
        IAuthTokenStore store,
        ILocalSettingsStore localSettings,
        MauiApiEndpointOptions apiEndpoint,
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
        _localSettings = localSettings;
        _apiEndpoint = apiEndpoint;
        _hub = hub;
        _localBoard = localBoard;
        _sync = sync;
        _syncStatus = syncStatus;
        _pause = pause;
        _activityLog = activityLog;
        _activityEvents = activityEvents;
        _stats = stats;
        _logger = logger;
        _pause.ModeChanged += OnSyncModeChanged;
        _apiEndpoint.Changed += OnEndpointChanged;
        // The layout, the widget, and a notification event all ask for the session at startup.
        // SecureStorage is slow on Android, so they share one load instead of each paying for
        // its own encrypted read.
        _load = new Lazy<Task>(() => LoadCoreAsync(CancellationToken.None));
    }

    public event EventHandler? Changed;

    public bool IsReady { get; private set; }
    public bool IsLoggedIn { get; private set; }
    public bool IsLocalOnly { get; private set; }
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

        if (!string.IsNullOrEmpty(t))
        {
            _localSettings.Write(LocalOnlyMode.SettingsKey, string.Empty);
            IsLoggedIn = true;
            IsLocalOnly = false;
            Email = e;
            IsReady = true;
            if (JwtAccessTokenDisplayClaims.IsExpired(t))
            {
                _syncStatus.SetProblem(Loc.System["Session expired. Sign in when online. Board changes stay on this device."]);
            }

            OnChanged();
            StartBackgroundHubAndSync();
            return;
        }

        if (string.Equals(_localSettings.Read(LocalOnlyMode.SettingsKey), "1", StringComparison.Ordinal))
        {
            IsLoggedIn = true;
            IsLocalOnly = true;
            Email = LocalOnlyMode.Email;
            IsReady = true;
            _syncStatus.ClearSyncState();
            OnChanged();
            return;
        }

        IsLoggedIn = false;
        IsLocalOnly = false;
        Email = e;
        IsReady = true;
        OnChanged();
    }

    public async Task SetSessionAsync(LoginResponse response, CancellationToken cancellationToken = default)
    {
        _localSettings.Write(LocalOnlyMode.SettingsKey, string.Empty);
        await _store.SetAccessTokenAsync(response.AccessToken, cancellationToken);
        await _store.SetEmailAsync(response.Email, cancellationToken);
        IsLoggedIn = true;
        IsLocalOnly = false;
        Email = response.Email;
        IsReady = true;
        _syncStatus.ClearSyncState();
        OnChanged();
        StartBackgroundHubAndSync();
    }

    public async Task EnterLocalOnlyModeAsync(CancellationToken cancellationToken = default)
    {
        await _hub.DisconnectAsync(cancellationToken);
        await _store.SetAccessTokenAsync(null, cancellationToken);
        await _store.SetEmailAsync(null, cancellationToken);
        _localSettings.Write(LocalOnlyMode.SettingsKey, "1");
        _syncStatus.ClearSyncState();
        IsLoggedIn = true;
        IsLocalOnly = true;
        Email = LocalOnlyMode.Email;
        IsReady = true;
        OnChanged();
    }

    public async Task ExitLocalOnlyModeAsync(CancellationToken cancellationToken = default)
    {
        await _hub.DisconnectAsync(cancellationToken);
        _localSettings.Write(LocalOnlyMode.SettingsKey, string.Empty);
        try
        {
            _stats.InvalidateCache();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Clearing the local statistics cache failed.");
        }

        IsLoggedIn = false;
        IsLocalOnly = false;
        Email = null;
        IsReady = true;
        OnChanged();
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

    private void OnSyncModeChanged(object? sender, BoardSyncMode mode)
    {
        if (IsLocalOnly)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                if (mode == BoardSyncMode.Paused)
                {
                    await _hub.DisconnectAsync(CancellationToken.None);
                    _syncStatus.SetProblem(BoardSyncCoordinator.PausedProblemMessage);
                }
                else if (mode == BoardSyncMode.OnDemand)
                {
                    await _hub.DisconnectAsync(CancellationToken.None);
                    _syncStatus.SetProblem(null);
                    await _sync.SyncNowAsync(CancellationToken.None);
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
                _logger.LogDebug(ex, "Sync mode change failed.");
            }
        });
    }

    private void OnEndpointChanged(object? sender, EventArgs e)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await _hub.DisconnectAsync(CancellationToken.None);
                if (IsLoggedIn && !IsLocalOnly)
                {
                    await ClearSessionAsync(CancellationToken.None);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Handling server URL change failed.");
            }
        });
    }

    public async Task ClearSessionAsync(CancellationToken cancellationToken = default)
    {
        await _clearGate.WaitAsync(cancellationToken);
        try
        {
            await _hub.DisconnectAsync(cancellationToken);
            if (!IsLoggedIn && !IsLocalOnly && string.IsNullOrEmpty(Email))
            {
                return;
            }

            // Clear activity while the session still names the user. The keys are
            // user-scoped, so clearing them removes only this account's data.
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
            _localSettings.Write(LocalOnlyMode.SettingsKey, string.Empty);
            await _store.SetAccessTokenAsync(null, cancellationToken);
            await _store.SetEmailAsync(null, cancellationToken);
            IsLoggedIn = false;
            IsLocalOnly = false;
            Email = null;
            OnChanged();
        }
        finally
        {
            _clearGate.Release();
        }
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
        IsLocalOnly = false;
        // The local mirror and the outbox stay on disk. The client replays them at the next sign in.
        var message = string.IsNullOrWhiteSpace(reason)
            ? Loc.System["Session expired. Sign in again. Board changes stay on this device. They sync after relogin."]
            : reason;
        _syncStatus.SetProblem(message);
        OnChanged();
    }

    public void Dispose()
    {
        _pause.ModeChanged -= OnSyncModeChanged;
        _apiEndpoint.Changed -= OnEndpointChanged;
        _clearGate.Dispose();
    }

    private void OnChanged()
    {
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
