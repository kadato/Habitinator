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
    private readonly ILogger<ApiSession> _logger;

    public ApiSession(
        IAuthTokenStore store,
        MauiBoardHubService hub,
        IBoardLocalStoreLifecycle localBoard,
        BoardSyncCoordinator sync,
        BoardSyncStatus syncStatus,
        BoardSyncPausePreference pause,
        ILogger<ApiSession> logger)
    {
        _store = store;
        _hub = hub;
        _localBoard = localBoard;
        _sync = sync;
        _syncStatus = syncStatus;
        _logger = logger;
        pause.PausedChanged += OnPauseChanged;
    }

    public event EventHandler? Changed;

    public bool IsReady { get; private set; }
    public bool IsLoggedIn { get; private set; }
    public string? Email { get; private set; }

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        var t = await _store.GetAccessTokenAsync(cancellationToken);
        var e = await _store.GetEmailAsync(cancellationToken);
        if (string.IsNullOrEmpty(e) && !string.IsNullOrEmpty(t))
        {
            e = JwtAccessTokenDisplayClaims.TryGetEmail(t);
            if (!string.IsNullOrEmpty(e))
            {
                await _store.SetEmailAsync(e, cancellationToken);
            }
        }

        IsLoggedIn = !string.IsNullOrEmpty(t);
        Email = e;
        IsReady = true;
        if (IsLoggedIn && JwtAccessTokenDisplayClaims.IsExpired(t))
        {
            _syncStatus.SetProblem("Session expired. Sign in when online. Board changes stay on this device.");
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
        await _store.SetAccessTokenAsync(null, cancellationToken);
        IsLoggedIn = false;
        // The local mirror and the outbox stay on disk. The client replays them at the next sign in.
        var message = string.IsNullOrWhiteSpace(reason)
            ? "Session expired. Sign in again. Board changes stay on this device. They sync after relogin."
            : reason;
        _syncStatus.SetProblem(message);
        OnChanged();
    }

    private void OnChanged()
    {
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
