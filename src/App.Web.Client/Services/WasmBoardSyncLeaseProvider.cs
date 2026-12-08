using App.Shared.RCL.Services.Board.Local;

using Microsoft.JSInterop;

namespace App.Web.Client.Services;

/// <summary>
///     Cross-tab sync lease built on the browser Web Locks API. The helper holds the lock
///     until the returned lease is disposed, so a second tab skips the drain instead of
///     sending the same outbox entries.
/// </summary>
public sealed class WasmBoardSyncLeaseProvider(
    IJSRuntime js,
    ILogger<WasmBoardSyncLeaseProvider> logger) : IBoardSyncLeaseProvider
{
    private const string HelpersScript = "_content/App.Shared.RCL/js/localFirstWeb.js";
    private bool _scriptLoaded;

    public async Task<IAsyncDisposable?> TryAcquireAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (!_scriptLoaded)
            {
                await js.InvokeVoidAsync("habitinatorLoadScript", cancellationToken, HelpersScript);
                _scriptLoaded = true;
            }

            var acquired = await js.InvokeAsync<bool>("habitinatorSyncLock.acquire", cancellationToken);
            return acquired ? new Lease(js, logger) : null;
        }
        catch (Exception ex)
        {
            // A lock API failure must not stop sync. Run without the lease.
            logger.LogDebug(ex, "The cross-tab sync lease is unavailable. Syncing without it.");
            return NoopLease.Instance;
        }
    }

    private sealed class Lease(IJSRuntime js, ILogger logger) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await js.InvokeVoidAsync("habitinatorSyncLock.release");
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Releasing the cross-tab sync lease failed.");
            }
        }
    }

    private sealed class NoopLease : IAsyncDisposable
    {
        public static readonly NoopLease Instance = new();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
