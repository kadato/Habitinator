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

    private static readonly TimeSpan ActiveSyncInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RetrySyncInterval = TimeSpan.FromSeconds(60);
    internal static readonly TimeSpan IdleSyncInterval = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan BackgroundSyncInterval = TimeSpan.FromMinutes(30);
    internal static readonly TimeSpan DefaultOnDemandEditDebounce = TimeSpan.FromSeconds(3);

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
    private readonly TimeSpan _onDemandEditDebounce;
    private readonly SemaphoreSlim _run = new(1, 1);
    private readonly Lock _lifecycleLock = new();
    private readonly CancellationTokenSource _appStopping = new();
    private readonly Channel<SyncRequest> _syncChannel = Channel.CreateUnbounded<SyncRequest>(new UnboundedChannelOptions
    {
        SingleReader = true
    });
    private volatile bool _isActive = true;
    private int _started;
    private bool _disposed;

    private readonly record struct SyncRequest(
        bool NotifyOnProgress,
        bool AllowWhileHidden,
        bool Debounce = false,
        bool ReevaluateScheduleOnly = false);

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
        IBoardSyncLeaseProvider? leaseProvider = null,
        TimeSpan? onDemandEditDebounce = null)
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
        _onDemandEditDebounce = onDemandEditDebounce ?? DefaultOnDemandEditDebounce;
        _pausePreference.ModeChanged += OnSyncModeChanged;
    }

    private void OnSyncModeChanged(object? sender, BoardSyncMode mode)
    {
        _syncChannel.Writer.TryWrite(new SyncRequest(
            NotifyOnProgress: false,
            AllowWhileHidden: false,
            Debounce: false,
            ReevaluateScheduleOnly: true));
    }

    /// <summary>
    ///     Starts the background sync loop. The hosts call this once after sign-in, so no
    ///     network work starts from a constructor. A second call is a no-op, and a disposed
    ///     coordinator ignores it.
    /// </summary>
    public void Start()
    {
        lock (_lifecycleLock)
        {
            if (_disposed || Interlocked.Exchange(ref _started, 1) == 1)
            {
                return;
            }

            var token = _appStopping.Token;
            _ = Task.Run(() => MonitorPeriodicLoopAsync(token), token);
        }
    }

    /// <summary>Runs the periodic loop and observes failures instead of dropping the task.</summary>
    private async Task MonitorPeriodicLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await PeriodicLoopAsync(cancellationToken);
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

    public void RequestDebouncedSync(bool notifyOnProgress = true)
    {
        _syncChannel.Writer.TryWrite(new SyncRequest(notifyOnProgress, AllowWhileHidden: false, Debounce: true));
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
        if (_users.IsLocalOnly)
        {
            return;
        }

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

            var (progressed, dataChanged) = await SyncOnceAsync(cancellationToken);
            if (progressed)
            {
                await RecordProgressAsync(notifyOnProgress && dataChanged, cancellationToken);
            }

            await ReportStuckAsync(cancellationToken);

            if (dataChanged)
            {
                await InvalidateStatisticsCacheAsync();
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
            await RefreshPendingCountAsync(cancellationToken);
        }
        finally
        {
            _status.SetSyncing(false);
        }
    }

    private async Task<(bool Progressed, bool DataChanged)> SyncOnceAsync(CancellationToken cancellationToken)
    {
        var drained = await DrainOutboxAsync(cancellationToken);
        var (pulled, pullChanged) = await _board.TryPullRemoteMirrorDetailedAsync(cancellationToken);

        try
        {
            await FlushPendingQueuesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogTrace(ex, "Activity and settings pending flush failed.");
        }

        return (drained || pulled, drained || pullChanged);
    }

    private async Task<bool> DrainOutboxAsync(CancellationToken cancellationToken)
    {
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

        return progressed;
    }

    private async Task RecordProgressAsync(bool notifyOnProgress, CancellationToken cancellationToken)
    {
        var syncedAt = DateTimeOffset.UtcNow;
        _status.SetLastSynced(syncedAt);
        try
        {
            await _board.SetLastSyncedUtcAsync(syncedAt, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Persisting the last-synced time failed.");
        }

        if (notifyOnProgress)
        {
            _ = NotifyRefreshInBackgroundAsync(cancellationToken);
        }
    }

    private async Task ReportStuckAsync(CancellationToken cancellationToken)
    {
        var stuck = await _board.TryGetStuckOutboxHintAsync(StuckAfterAttempts, cancellationToken);
        _status.SetProblem(stuck);
        await RefreshPendingCountAsync(cancellationToken);
    }

    private bool TryGetDirectService<T>(out T? service) where T : class
    {
        try
        {
            service = _services.GetService<T>();
            return true;
        }
        catch (InvalidOperationException)
        {
            service = null;
            return false;
        }
    }

    private async Task InvalidateStatisticsCacheAsync()
    {
        try
        {
            if (TryGetDirectService<IActivityStatisticsReader>(out var directStats))
            {
                directStats?.MarkStale();
                return;
            }

            await using var scope = _services.CreateAsyncScope();
            var stats = scope.ServiceProvider.GetService<IActivityStatisticsReader>();
            stats?.MarkStale();
        }
        catch (Exception ex)
        {
            _logger.LogTrace(ex, "Could not invalidate stats cache after sync.");
        }
    }

    private async Task<T> WithPendingQueueServicesAsync<T>(
        Func<IUserActivityLogService?, INotificationSettingsService?, IUserPreferencesService?, Task<T>> action)
    {
        if (TryGetDirectService<IUserActivityLogService>(out var directActivity)
            && TryGetDirectService<INotificationSettingsService>(out var directNotifications)
            && TryGetDirectService<IUserPreferencesService>(out var directPrefs))
        {
            return await action(directActivity, directNotifications, directPrefs);
        }

        await using var scope = _services.CreateAsyncScope();
        return await action(
            scope.ServiceProvider.GetService<IUserActivityLogService>(),
            scope.ServiceProvider.GetService<INotificationSettingsService>(),
            scope.ServiceProvider.GetService<IUserPreferencesService>());
    }

    private async Task FlushPendingQueuesAsync(CancellationToken cancellationToken)
    {
        await WithPendingQueueServicesAsync(async (activityLog, notifications, preferences) =>
        {
            await FlushPendingQueuesCoreAsync(activityLog, notifications, preferences, cancellationToken);
            return true;
        });
    }

    private static async Task FlushPendingQueuesCoreAsync(
        IUserActivityLogService? activityLog,
        INotificationSettingsService? notifications,
        IUserPreferencesService? preferences,
        CancellationToken cancellationToken)
    {
        if (activityLog is RemoteUserActivityLogService remoteFlush)
        {
            await remoteFlush.TryFlushPendingAsync(cancellationToken);
        }

        if (notifications is ISettingsSyncFlush notificationFlush)
        {
            await notificationFlush.FlushPendingAsync(cancellationToken);
        }

        if (preferences is ISettingsSyncFlush prefsFlush)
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
                (activityPending, settingsPending) = await WithPendingQueueServicesAsync(
                    (activityLog, notifications, preferences) =>
                        CountPendingQueuesAsync(activityLog, notifications, preferences, cancellationToken));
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

    private static async Task<(int ActivityPending, int SettingsPending)> CountPendingQueuesAsync(
        IUserActivityLogService? activityLog,
        INotificationSettingsService? notifications,
        IUserPreferencesService? preferences,
        CancellationToken cancellationToken)
    {
        var activityPending = 0;
        var settingsPending = 0;
        if (activityLog is RemoteUserActivityLogService remote)
        {
            activityPending = await remote.GetPendingCountAsync(cancellationToken);
        }

        if (notifications is ISettingsSyncFlush notificationFlush
            && notificationFlush.HasPending())
        {
            settingsPending++;
        }

        if (preferences is ISettingsSyncFlush prefsFlush
            && prefsFlush.HasPending())
        {
            settingsPending++;
        }

        return (activityPending, settingsPending);
    }

    private async Task PeriodicLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await WaitForInitialLoadAsync(cancellationToken);

            // Pull once right after the first board load so remote changes and the
            // sync status show up without waiting for the first timer tick.
            if (!await TryRunInitialSyncAsync(cancellationToken))
            {
                return;
            }

            while (!cancellationToken.IsCancellationRequested)
            {
                var notifyOnProgress = true;
                var allowWhileHidden = false;
                var shouldDebounce = false;
                var reevaluateOnly = false;
                var nextDelay = NextSyncDelay();

                if (nextDelay == Timeout.InfiniteTimeSpan)
                {
                    var request = await _syncChannel.Reader.ReadAsync(cancellationToken);
                    notifyOnProgress = request.NotifyOnProgress;
                    allowWhileHidden = request.AllowWhileHidden;
                    shouldDebounce = request.Debounce;
                    reevaluateOnly = request.ReevaluateScheduleOnly;
                }
                else
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    var channelTask = _syncChannel.Reader.WaitToReadAsync(cts.Token).AsTask();
                    var delayTask = Task.Delay(nextDelay, cts.Token);
                    var completed = await Task.WhenAny(channelTask, delayTask);
                    if (completed == channelTask && await channelTask)
                    {
                        var request = await _syncChannel.Reader.ReadAsync(cancellationToken);
                        notifyOnProgress = request.NotifyOnProgress;
                        allowWhileHidden = request.AllowWhileHidden;
                        shouldDebounce = request.Debounce;
                        reevaluateOnly = request.ReevaluateScheduleOnly;
                    }

                    await cts.CancelAsync();
                }

                if (reevaluateOnly)
                {
                    continue;
                }

                if (shouldDebounce
                    && _pausePreference.Mode == BoardSyncMode.OnDemand
                    && _onDemandEditDebounce > TimeSpan.Zero)
                {
                    (notifyOnProgress, allowWhileHidden) = await CoalesceDebouncedRequestsAsync(
                        notifyOnProgress,
                        allowWhileHidden,
                        cancellationToken);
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

    private async Task WaitForInitialLoadAsync(CancellationToken cancellationToken)
    {
        if (_initialLoad.IsComplete)
        {
            return;
        }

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

    private async Task<bool> TryRunInitialSyncAsync(CancellationToken cancellationToken)
    {
        if (_users.IsLocalOnly)
        {
            return true;
        }

        try
        {
            await RunPullAndDrainAsync(notifyOnProgress: true, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogTrace(ex, "Initial board sync failed.");
        }

        return true;
    }

    private async Task<(bool NotifyOnProgress, bool AllowWhileHidden)> CoalesceDebouncedRequestsAsync(
        bool notifyOnProgress,
        bool allowWhileHidden,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var nextRequestTask = _syncChannel.Reader.WaitToReadAsync(cts.Token).AsTask();
            var debounceTask = Task.Delay(_onDemandEditDebounce, cts.Token);
            var winner = await Task.WhenAny(nextRequestTask, debounceTask);
            if (winner != nextRequestTask || !await nextRequestTask)
            {
                await cts.CancelAsync();
                break;
            }

            var next = await _syncChannel.Reader.ReadAsync(cancellationToken);
            await cts.CancelAsync();
            if (next.ReevaluateScheduleOnly)
            {
                break;
            }

            notifyOnProgress |= next.NotifyOnProgress;
            allowWhileHidden |= next.AllowWhileHidden;
            if (!next.Debounce)
            {
                break;
            }
        }

        return (notifyOnProgress, allowWhileHidden);
    }

    internal TimeSpan ComputeNextSyncDelay() => NextSyncDelay();

    /// <summary>
    ///     Picks the next poll gap. Work that is queued retries quickly. An idle client
    ///     polls slowly so a background tab does not keep the server awake for nothing.
    ///     In <see cref="BoardSyncMode.OnDemand" /> mode, the coordinator disables idle polling.
    /// </summary>
    private TimeSpan NextSyncDelay()
    {
        TimeSpan baseDelay;
        if (_users.IsLocalOnly || _pausePreference.IsPaused)
        {
            return Timeout.InfiniteTimeSpan;
        }
        else if (_status.IsOffline)
        {
            baseDelay = BackgroundSyncInterval;
        }
        else if (!string.IsNullOrEmpty(_status.SyncProblemMessage))
        {
            baseDelay = RetrySyncInterval;
        }
        else if (!_isActive)
        {
            return _pausePreference.Mode == BoardSyncMode.OnDemand
                ? Timeout.InfiniteTimeSpan
                : BackgroundSyncInterval;
        }
        else if (_status.PendingCount > 0)
        {
            baseDelay = ActiveSyncInterval;
        }
        else if (_pausePreference.Mode == BoardSyncMode.OnDemand)
        {
            return Timeout.InfiniteTimeSpan;
        }
        else
        {
            baseDelay = IdleSyncInterval;
        }

        var jitter = 0.8 + (Random.Shared.NextDouble() * 0.4);
        return TimeSpan.FromMilliseconds(baseDelay.TotalMilliseconds * jitter);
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
        lock (_lifecycleLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _pausePreference.ModeChanged -= OnSyncModeChanged;
            _appStopping.Cancel();
            _appStopping.Dispose();
            _run.Dispose();
        }
    }
}
#pragma warning restore S107
