using App.Shared.RCL.Services.Board.Local;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace App.Shared.RCL.Services;

/// <summary>
///     Public JS-invokable target for board refresh over SignalR and visibility changes. DotNetObjectReference requires a public
///     type.
/// </summary>
public sealed class BoardRemoteNotifyBridge(IRemoteBoardRefreshService refresh, IServiceProvider services)
{
    [JSInvokable]
    public Task OnBoardChanged()
    {
        return refresh.NotifyFromRemoteAsync();
    }

    [JSInvokable]
    public async Task OnBecameVisible()
    {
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
        catch
        {
            // Best effort. Refresh below still runs.
        }

        await refresh.NotifyFromRemoteAsync();
    }

    [JSInvokable]
    public void OnBecameHidden()
    {
        try
        {
            services.GetService<IBoardSyncRequestor>()?.SetActive(false);
        }
        catch
        {
            // Best effort. The next visibility event corrects the state.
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
        catch
        {
            // Best effort. Coordinator probe corrects state on next tick.
        }

        return Task.CompletedTask;
    }
}
