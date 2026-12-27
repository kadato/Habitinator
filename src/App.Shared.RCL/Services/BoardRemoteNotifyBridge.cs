using App.Shared.RCL.Services.Board.Local;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace App.Shared.RCL.Services;

/// <summary>
///     Public JS-invokable target for board refresh over SignalR and visibility changes. DotNetObjectReference requires a public
///     type.
/// </summary>
public sealed class BoardRemoteNotifyBridge(
    IRemoteBoardRefreshService refresh,
    IServiceProvider services,
    ILogger<BoardRemoteNotifyBridge>? logger = null)
{
    /// <summary>Raised when the tab or WebView changes visibility. Passes <c>true</c> when visible and <c>false</c> when hidden.</summary>
    public event EventHandler<bool>? VisibilityChanged;

    [JSInvokable]
    public Task OnBoardChanged()
    {
        return refresh.NotifyFromRemoteAsync();
    }

    [JSInvokable]
    public async Task OnBecameVisible()
    {
        RaiseVisibilityChanged(true);

        try
        {
            var requestor = services.GetService<IBoardSyncRequestor>();
            requestor?.SetActive(true);

            var paused = services.GetService<IBoardSyncStatus>()?.IsPaused
                ?? services.GetService<BoardSyncStatus>()?.IsPaused
                ?? false;
            if (!paused && refresh is not SyncBeforeNotifyRefreshService)
            {
                requestor?.RequestSync();
            }
        }
        catch (Exception ex)
        {
            // Best effort. Refresh below still runs.
            logger?.LogDebug(ex, "Could not update sync request state on visibility change.");
        }

        await refresh.NotifyFromRemoteAsync();
    }

    [JSInvokable]
    public void OnBecameHidden()
    {
        RaiseVisibilityChanged(false);

        try
        {
            services.GetService<IBoardSyncRequestor>()?.SetActive(false);
        }
        catch (Exception ex)
        {
            // Best effort. The next visibility event corrects the state.
            logger?.LogDebug(ex, "Could not update sync request state when hidden.");
        }
    }

    [JSInvokable]
    public Task OnWentOffline()
    {
        try
        {
            var status = services.GetService<BoardSyncStatus>();
            if (status is not null)
            {
                status.UpdateOffline(true);
                if (string.IsNullOrEmpty(status.SyncProblemMessage))
                {
                    status.SetProblem(Loc.System["You're offline."]);
                }
            }
        }
        catch (Exception ex)
        {
            // Best effort. Coordinator probe corrects state on next tick.
            logger?.LogDebug(ex, "Could not mark the board offline.");
        }

        return Task.CompletedTask;
    }

    private void RaiseVisibilityChanged(bool visible)
    {
        try
        {
            VisibilityChanged?.Invoke(this, visible);
        }
        catch (Exception ex)
        {
            // Best effort. Refresh below still runs.
            logger?.LogDebug(ex, "A visibility subscriber failed.");
        }
    }
}
