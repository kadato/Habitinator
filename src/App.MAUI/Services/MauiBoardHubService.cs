using App.Shared.RCL.Hubs;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;

using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;

namespace App.MAUI.Services;

#pragma warning disable CA1001, S2930 // DI singleton: owns long-lived disposable state and is never disposed by the container.
public sealed partial class MauiBoardHubService(
    IRemoteBoardRefreshService refresh,
    MauiApiEndpointOptions api,
    ILogger<MauiBoardHubService> logger,
    BoardSyncPausePreference pausePreference)
{
    private static readonly TimeSpan ResumeProbeTimeout = TimeSpan.FromMilliseconds(150);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private HubConnection? _connection;
    private long _connectionGeneration;

    public Task EnsureConnectedAsync(CancellationToken cancellationToken = default) =>
        EnsureConnectedAsync(probeIfConnected: false, cancellationToken);

    public async Task EnsureConnectedAsync(bool probeIfConnected, CancellationToken cancellationToken = default)
    {
        if (!pausePreference.AllowsLiveHub)
        {
            return;
        }

        try
        {
            if (Connectivity.Current.NetworkAccess is not (NetworkAccess.Internet or NetworkAccess.ConstrainedInternet))
            {
                return;
            }
        }
        catch
        {
            // Best effort. Try connect below and let it fail with a log.
        }

        var t = await AuthTokenStore.GetAccessTokenAsync(cancellationToken);
        if (string.IsNullOrEmpty(t))
        {
            return;
        }

        if (JwtAccessTokenDisplayClaims.IsExpired(t))
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_connection is { State: HubConnectionState.Connected } existing)
            {
                if (!probeIfConnected || await ProbeAliveAsync(existing, cancellationToken))
                {
                    return;
                }

                logger.LogDebug("SignalR board hub probe timed out after resume; replacing connection.");
            }

            await DisposeConnectionAsync();

            var generation = Interlocked.Increment(ref _connectionGeneration);
            var baseAddress = new Uri(api.BaseUrlWithTrailingSlash, UriKind.Absolute);
            var hubUri = new Uri(baseAddress, "hubs/board");
            var hub = new HubConnectionBuilder()
                .WithUrl(
                    hubUri,
                    o => { o.AccessTokenProvider = () => AuthTokenStore.GetAccessTokenAsync(CancellationToken.None); })
                .WithAutomaticReconnect(FullJitterRetryPolicy.Instance)
                .Build();

            hub.On(BoardHubClient.BoardChanged, () => OnBoardChangedAsync(generation));
            _connection = hub;
            try
            {
                await _connection.StartAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await DisposeConnectionAsync();
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "SignalR board hub could not connect to {HubUrl}. Live sync is off until the API is running and reachable.",
                    hubUri);
                await DisposeConnectionAsync();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            Interlocked.Increment(ref _connectionGeneration);
            await DisposeConnectionAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<bool> ProbeAliveAsync(HubConnection connection, CancellationToken cancellationToken)
    {
        using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        probeCts.CancelAfter(ResumeProbeTimeout);
        try
        {
            await connection.InvokeAsync("Ping", probeCts.Token);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private async Task OnBoardChangedAsync(long generation)
    {
        if (Volatile.Read(ref _connectionGeneration) != generation)
        {
            return;
        }

        try
        {
            await refresh.NotifyFromRemoteAsync(CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            // Ignore cancellation from a superseded refresh.
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "SignalR board-changed notification failed.");
        }
    }

    private async Task DisposeConnectionAsync()
    {
        if (_connection is null)
        {
            return;
        }

        var connection = _connection;
        _connection = null;
        try
        {
            await connection.DisposeAsync();
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Failed to dispose the board hub connection.");
        }
    }

    /// <summary>Marc Brooker Full Jitter backoff: uniform random in [0, min(cap, base * 2^attempt)].</summary>
    private sealed class FullJitterRetryPolicy : IRetryPolicy
    {
        internal static readonly FullJitterRetryPolicy Instance = new();

        private const double BaseDelayMs = 1_000;
        private const double MaxDelayMs = 30_000;

        public TimeSpan? NextRetryDelay(RetryContext retryContext)
        {
            var exponent = Math.Min(retryContext.PreviousRetryCount, 10);
            var upperBoundMs = Math.Min(MaxDelayMs, BaseDelayMs * Math.Pow(2, exponent));
            var delayMs = Random.Shared.NextDouble() * upperBoundMs;
            return TimeSpan.FromMilliseconds(delayMs);
        }
    }
}
#pragma warning restore CA1001, S2930
