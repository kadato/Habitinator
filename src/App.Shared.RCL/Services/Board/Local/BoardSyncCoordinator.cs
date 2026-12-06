using System.Threading.Channels;

using App.Shared.RCL.Services.Remote;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace App.Shared.RCL.Services.Board.Local;

/// <summary>Shared periodic drain and pull. Resume, hub events, visibility changes, and a timer trigger it.</summary>
#pragma warning disable S107 // Coordinator joins board store, user keys, sync status, refresh, logging, and scope factory; grouping would hide DI wiring.
public sealed partial class BoardSyncCoordinator : IBoardSyncRequestor, IDisposable
{
    private const int StuckAfterAttempts = 8;

    public static string PausedProblemMessage => Loc.System["Auto-sync is off."];

    private readonly LocalFirstBoardDataService _board;
    private readonly ICurrentUserKeyProvider _users;
    private readonly BoardSyncStatus _status;
    private readonly BoardSyncPausePreference _pausePreference;
    private readonly BoardInitialLoadSignal _initialLoad;
    private readonly RemoteBoardRefreshService _refresh;
    private readonly ILogger<BoardSyncCoordinator> _logger;
    private readonly IServiceProvider _services;
    private readonly Func<bool> _isOfflineProbe;
    private readonly IBoardSyncLeaseProvider? _leaseProvider;
    private readonly SemaphoreSlim _run = new(1, 1);
    private readonly PeriodicTimer _timer = new(TimeSpan.FromSeconds(60));
    private readonly CancellationTokenSource _appStopping = new();
    private readonly Channel<SyncRequest> _syncChannel = Channel.CreateBounded<SyncRequest>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropOldest
    });
    private volatile bool _isActive = true;
    private int _started;
    private bool _disposed;

    private readonly record struct SyncRequest(bool NotifyOnProgress, bool AllowWhileHidden);

    public BoardSyncCoordinator(
        LocalFirstBoardDataService board,
        ICurrentUserKeyProvider users,
        BoardSyncStatus status,
        BoardSyncPausePreference pausePreference,
        BoardInitialLoadSignal initialLoad,
        RemoteBoardRefreshService refresh,
        ILogger<BoardSyncCoordinator> logger,
        IServiceProvider services,
        Func<bool>? isOfflineProbe = null,
        IBoardSyncLeaseProvider? leaseProvider = null)
    {
        _board = board;
        _users = users;
        _status = status;
        _pausePreference = pausePreference;
        _initialLoad = initialLoad;
        _refresh = refresh;
        _logger = logger;
        _services = services;
        _isOfflineProbe = isOfflineProbe ?? (() => false);
        _leaseProvider = leaseProvider;
    }

    /// <summary>
    ///     Starts the background sync loop. The hosts call this once after sign-in, so no
    ///     network work starts from a constructor. A second call is a no-op, and a disposed
    ///     coordinator ignores it.
    /// </summary>
    public void Start()
    {
        if (_disposed || Interlocked.Exchange(ref _started, 1) == 1)
        {
            return;
        }

        _ = Task.Run(MonitorPeriodicLoopAsync, _appStopping.Token);
    }

    /// <summary>Runs the periodic loop and observes failures instead of dropping the task.</summary>
    private async Task MonitorPeriodicLoopAsync()
    {
        try
        {
            await PeriodicLoopAsync(_appStopping.Token);
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The board sync loop stopped unexpectedly.");
        }
    }

    public void RequestSync(bool notifyOnProgress = true)
    {
        _syncChannel.Writer.TryWrite(new SyncRequest(notifyOnProgress, AllowWhileHidden: false));
    }

    public void RequestBackgroundSync()
    {
        _syncChannel.Writer.TryWrite(new SyncRequest(NotifyOnProgress: false, AllowWhileHidden: true));
    }

    public void SetActive(bool active)
    {
        _isActive = active;
    }

    public Task SyncNowAsync(CancellationToken cancellationToken = default) =>
        RunPullAndDrainAsync(false, cancellationToken, bypassPause: true);

    public async Task RunPullAndDrainAsync(
        bool notifyOnProgress,
        CancellationToken cancellationToken,
        bool bypassPause = false,
        bool allowWhileHidden = false)
    {
        await _run.WaitAsync(cancellationToken);
        IAsyncDisposable? lease = null;
        try
        {
            if (_leaseProvider is not null)
            {
                // Another tab already holds the lease and is draining the same outbox.
                // Skipping here avoids duplicate work. The hub and the timer cover this
                // tab's next chance to sync.
                lease = await _leaseProvider.TryAcquireAsync(cancellationToken);
                if (lease is null)
                {
                    return;
                }
            }

            await RunPullAndDrainCoreAsync(notifyOnProgress, cancellationToken, bypassPause, allowWhileHidden);
        }
        finally
        {
            if (lease is not null)
            {
                try
                {
                    await lease.DisposeAsync();
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Releasing the cross-tab sync lease failed.");
                }
            }

            try
            {
                _run.Release();
            }
            catch (ObjectDisposedException)
            {
                // Shutdown disposed the semaphore while this run was in flight.
            }
        }
    }

    private async Task RunPullAndDrainCoreAsync(
        bool notifyOnProgress,
        CancellationToken cancellationToken,
        bool bypassPause = false,
        bool allowWhileHidden = false)
    {
        // Skip the fallback poll while the tab is hidden or the app is backgrounded.
        // A hidden client stops polling so Neon can suspend. A client that becomes
        // visible syncs immediately. Background sync passes allowWhileHidden so the
        // service worker's wake-up is not ignored.
        if (!_isActive && !bypassPause && !allowWhileHidden)
        {
            return;
        }

        if (_pausePreference.IsPaused && !bypassPause)
        {
            _status.SetProblem(PausedProblemMessage);
            await RefreshPendingCountAsync(cancellationToken);
            return;
        }

        _status.SetSyncing(true);
        try
        {
            _status.RefreshConnectivity(_isOfflineProbe);
            if (_status.IsOffline)
            {
                _status.SetProblem(Loc.System["You're offline."]);
                await RefreshPendingCountAsync(cancellationToken);
                return;
            }

            if (!await _users.HasAuthAsync(cancellationToken))
            {
                return;
            }

            var progressed = false;
            var attempted = new HashSet<Guid>();
            while (true)
            {
                // A retro save queues several completion rows. They update
                // separate dailies for the same day, so send them together.
                if (await _board.TryDrainRetroCompletionBatchAsync(
                        LocalFirstBoardDataService.RetroCompletionBatchMaxSize, cancellationToken) > 0)
                {
                    progressed = true;
                    continue;
                }

                // Bulk archive, delete, move, and toggle commands queue one row
                // per item. Each operation changes a separate row, so send the
                // rows together.
                if (await _board.TryDrainIndependentBatchAsync(
                        LocalFirstBoardDataService.IndependentBatchMaxSize, cancellationToken) > 0)
                {
                    progressed = true;
                    continue;
                }

                // Creates and mixed-kind runs stay in strict order. A failed
                // operation is recorded and skipped for the rest of this pass,
                // so it cannot block newer work until the next tick.
                var drain = await _board.TryDrainNextOutboxOperationAsync(attempted, cancellationToken);
                if (drain == OutboxDrainResult.Drained)
                {
                    progressed = true;
                    continue;
                }

                if (drain == OutboxDrainResult.Failed)
                {
                    continue;
                }

                break;
            }

            if (await _board.TryPullRemoteMirrorAsync(cancellationToken))
            {
                progressed = true;
            }

            try
            {
                await FlushPendingQueuesAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogTrace(ex, "Activity and settings pending flush failed.");
            }

            if (progressed)
            {
                _status.SetLastSynced(DateTimeOffset.UtcNow);
                if (notifyOnProgress)
                {
                    _ = NotifyRefreshInBackgroundAsync(cancellationToken);
                }
            }

            var stuck = await _board.TryGetStuckOutboxHintAsync(StuckAfterAttempts, cancellationToken);
            _status.SetProblem(stuck);
            await RefreshPendingCountAsync(cancellationToken);

            if (progressed)
            {
                try
                {
                    using var scope = _services.CreateScope();
                    var stats = scope.ServiceProvider.GetService<IActivityStatisticsReader>();
                    stats?.InvalidateCache();
                }
                catch (Exception ex)
                {
                    _logger.LogTrace(ex, "Could not invalidate stats cache after sync.");
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Board sync tick failed.");
            _status.SetProblem(Loc.System["Couldn't sync."]);
        }
        finally
        {
            _status.SetSyncing(false);
        }
    }

    private async Task FlushPendingQueuesAsync(CancellationToken cancellationToken)
    {
        using var scope = _services.CreateScope();
        if (scope.ServiceProvider.GetService<IUserActivityLogService>() is RemoteUserActivityLogService remoteFlush)
        {
            await remoteFlush.TryFlushPendingAsync(cancellationToken);
        }

        if (scope.ServiceProvider.GetService<INotificationSettingsService>() is ISettingsSyncFlush notificationFlush)
        {
            await notificationFlush.FlushPendingAsync(cancellationToken);
        }

        if (scope.ServiceProvider.GetService<IUserPreferencesService>() is ISettingsSyncFlush prefsFlush)
        {
            await prefsFlush.FlushPendingAsync(cancellationToken);
        }
    }

    private async Task RefreshPendingCountAsync(CancellationToken cancellationToken)
    {
        try
        {
            var boardPending = await _board.GetPendingOutboxCountAsync(cancellationToken);
            var activityPending = 0;
            var settingsPending = 0;
            try
            {
                using var scope = _services.CreateScope();
                if (scope.ServiceProvider.GetService<IUserActivityLogService>() is RemoteUserActivityLogService remote)
                {
                    activityPending = await remote.GetPendingCountAsync(cancellationToken);
                }

                if (scope.ServiceProvider.GetService<INotificationSettingsService>() is ISettingsSyncFlush notificationFlush
                    && notificationFlush.HasPending())
                {
                    settingsPending++;
                }

                if (scope.ServiceProvider.GetService<IUserPreferencesService>() is ISettingsSyncFlush prefsFlush
                    && prefsFlush.HasPending())
                {
                    settingsPending++;
                }
            }
            catch (Exception ex)
            {
                _logger.LogTrace(ex, "Could not read activity pending count.");
            }

            _status.SetPendingCount(boardPending + activityPending + settingsPending);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogTrace(ex, "Could not refresh sync pending count.");
        }
    }

    private async Task PeriodicLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!_initialLoad.IsComplete)
            {
                var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnCompleted(object? sender, EventArgs e) => tcs.TrySetResult();
                _initialLoad.Completed += OnCompleted;
                try
                {
                    if (!_initialLoad.IsComplete)
                    {
                        await tcs.Task.WaitAsync(cancellationToken);
                    }
                }
                finally
                {
                    _initialLoad.Completed -= OnCompleted;
                }
            }

            // Pull once right after the first board load so remote changes and the
            // sync status show up without waiting for the first timer tick.
            try
            {
                await RunPullAndDrainAsync(notifyOnProgress: true, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogTrace(ex, "Initial board sync failed.");
            }

            while (!cancellationToken.IsCancellationRequested)
            {
                var notifyOnProgress = true;
                var allowWhileHidden = false;
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var channelTask = _syncChannel.Reader.ReadAsync(cts.Token).AsTask();
                var timerTask = _timer.WaitForNextTickAsync(cts.Token).AsTask();
                var completed = await Task.WhenAny(channelTask, timerTask);
                await cts.CancelAsync();

                if (completed == channelTask)
                {
                    var request = await channelTask;
                    notifyOnProgress = request.NotifyOnProgress;
                    allowWhileHidden = request.AllowWhileHidden;
                }

                try
                {
                    await RunPullAndDrainAsync(notifyOnProgress, cancellationToken, allowWhileHidden: allowWhileHidden);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogTrace(ex, "Periodic or requested board sync failed.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
    }

    private async Task NotifyRefreshInBackgroundAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _refresh.NotifyFromRemoteAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutdown.
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Notifying board refresh subscribers failed.");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _appStopping.Cancel();
        _appStopping.Dispose();
        _timer.Dispose();
        _run.Dispose();
    }
}
#pragma warning restore S107
