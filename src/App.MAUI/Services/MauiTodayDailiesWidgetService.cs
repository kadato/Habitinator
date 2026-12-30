using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;
using App.Shared.RCL.Services.Widgets;

using Microsoft.Extensions.Logging;

using DailyItem = global::App.Shared.RCL.Models.DailyItem;

namespace App.MAUI.Services;

/// <summary>
///     Keeps the home-screen widget's saved dailies up to date with the local board. The widget
///     renders from the saved schedule fields for whatever day it is shown, so the file only has
///     to be rewritten when the board itself changes.
/// </summary>
public sealed class MauiTodayDailiesWidgetService : IDisposable
{
    private readonly LocalFirstBoardDataService _board;
    private readonly ApiSession _session;
    private readonly BoardInitialLoadSignal _initialLoad;
    private readonly RemoteBoardRefreshService? _remoteRefresh;
    private readonly ILogger<MauiTodayDailiesWidgetService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Lock _disposeLock = new();

    private int _refreshRequested;
    private int _loopRunning;
    private int _disposed;
    private int _resourcesDisposed;
    private bool _started;

    /// <summary>
    ///     Last payload written. A mutation that leaves the widget's dailies unchanged skips
    ///     the disk write and refresh.
    /// </summary>
    private string? _lastWrittenJson;

    public MauiTodayDailiesWidgetService(
        LocalFirstBoardDataService board,
        ApiSession session,
        BoardInitialLoadSignal initialLoad,
        ILogger<MauiTodayDailiesWidgetService> logger,
        RemoteBoardRefreshService? remoteRefresh = null)
    {
        _board = board;
        _session = session;
        _initialLoad = initialLoad;
        _logger = logger;
        _remoteRefresh = remoteRefresh;
    }

    private static string SnapshotPath =>
        Path.Combine(FileSystem.AppDataDirectory, TodayDailiesWidgetSnapshot.FileName);

    /// <summary>Subscribes to the board and writes the first snapshot. Safe to call more than once.</summary>
    public void Start()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        _board.Mutated += OnBoardChanged;
        _session.Changed += OnBoardChanged;
        _remoteRefresh?.RegisterForRemoteRefresh(OnRemoteRefreshedAsync);
        RequestRefresh();
    }

    /// <summary>Asks for a snapshot write, coalescing bursts of board changes into one write.</summary>
    public void RequestRefresh()
    {
        Interlocked.Exchange(ref _refreshRequested, 1);
        StartLoopIfIdle();
    }

    private void OnBoardChanged(object? sender, EventArgs e) => RequestRefresh();

    private Task OnRemoteRefreshedAsync()
    {
        RequestRefresh();
        return Task.CompletedTask;
    }

    private void StartLoopIfIdle()
    {
        if (Volatile.Read(ref _disposed) != 0
            || Interlocked.CompareExchange(ref _loopRunning, 1, 0) != 0)
        {
            return;
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            Interlocked.Exchange(ref _loopRunning, 0);
            DisposeResources();
            return;
        }

        // The loop observes _shutdown.Token itself. Passing it to Task.Run would skip the
        // loop's finally block when shutdown races with scheduling and leak the resources.
        _ = Task.Run(RunRefreshLoopAsync, CancellationToken.None);
    }

    private async Task RunRefreshLoopAsync()
    {
        try
        {
            do
            {
                Interlocked.Exchange(ref _refreshRequested, 0);
                await Task.Delay(250, _shutdown.Token);
                await RefreshAsync(_shutdown.Token);
            }
            while (Volatile.Read(ref _disposed) == 0
                   && Interlocked.CompareExchange(ref _refreshRequested, 0, 0) == 1);
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not write the home-screen widget snapshot.");
        }
        finally
        {
            Interlocked.Exchange(ref _loopRunning, 0);
            if (Volatile.Read(ref _disposed) != 0)
            {
                DisposeResources();
            }
            else if (!_shutdown.IsCancellationRequested
                     && Interlocked.CompareExchange(ref _refreshRequested, 0, 0) == 1)
            {
                StartLoopIfIdle();
            }
        }
    }

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
#if ANDROID
        var changed = false;
#endif
        try
        {
            if (!_session.IsReady)
            {
                await _session.LoadAsync(cancellationToken);
            }

            var isSignedIn = _session.IsLoggedIn;

            IReadOnlyList<DailyItem> dailies = [];
            if (isSignedIn)
            {
                // The board's first read owns the DB gate. A widget read before it adds about a
                // second to first paint on a phone.
                await _initialLoad.WaitForCompletionAsync(TimeSpan.FromSeconds(5), cancellationToken);
                var snapshot = await _board.GetSnapshotAsync(cancellationToken);
                dailies = snapshot.Dailies;
            }

            var payload = new TodayDailiesWidgetSnapshot(isSignedIn, dailies);
#if ANDROID
            changed = WriteSnapshot(payload);
#else
            WriteSnapshot(payload);
#endif
        }
        finally
        {
            _gate.Release();
        }

#if ANDROID
        if (changed)
        {
            TodayDailiesWidgetRenderer.RefreshAll();
        }
#endif
    }

#pragma warning disable S3241 // The result drives the Android widget repaint. Other targets write the snapshot and never repaint.
    private bool WriteSnapshot(TodayDailiesWidgetSnapshot payload)
    {
        var semanticJson = SharedJson.Serialize(new TodayDailiesWidgetSnapshot(payload.IsSignedIn, payload.Dailies));
        if (string.Equals(semanticJson, _lastWrittenJson, StringComparison.Ordinal))
        {
            return false;
        }

        var now = DateTimeOffset.UtcNow;
        var envelope = payload with
        {
            UpdatedAtUtc = payload.UpdatedAtUtc ?? now,
            ExpiresAtUtc = payload.ExpiresAtUtc ?? now.AddHours(24)
        };
        var json = SharedJson.Serialize(envelope);
        var path = SnapshotPath;
        var temp = path + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, path, overwrite: true);
        _lastWrittenJson = semanticJson;
        return true;
    }
#pragma warning restore S3241

    public void Dispose()
    {
        lock (_disposeLock)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            _shutdown.Cancel();
            Volatile.Write(ref _disposed, 1);
        }

        _board.Mutated -= OnBoardChanged;
        _session.Changed -= OnBoardChanged;
        _remoteRefresh?.UnregisterForRemoteRefresh(OnRemoteRefreshedAsync);

        if (Interlocked.CompareExchange(ref _loopRunning, 0, 0) == 0)
        {
            DisposeResources();
        }
    }

    private void DisposeResources()
    {
        if (Interlocked.Exchange(ref _resourcesDisposed, 1) != 0)
        {
            return;
        }

        _gate.Dispose();
        _shutdown.Dispose();
    }
}
