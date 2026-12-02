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
    private readonly IApiSession _session;
    private readonly RemoteBoardRefreshService? _remoteRefresh;
    private readonly ILogger<MauiTodayDailiesWidgetService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private int _refreshRequested;
    private int _loopRunning;
    private bool _started;

    public MauiTodayDailiesWidgetService(
        LocalFirstBoardDataService board,
        IApiSession session,
        ILogger<MauiTodayDailiesWidgetService> logger,
        RemoteBoardRefreshService? remoteRefresh = null)
    {
        _board = board;
        _session = session;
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
        if (Interlocked.CompareExchange(ref _loopRunning, 1, 0) != 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                do
                {
                    Interlocked.Exchange(ref _refreshRequested, 0);
                    await Task.Delay(250);
                    await RefreshAsync();
                }
                while (Interlocked.CompareExchange(ref _refreshRequested, 0, 0) == 1);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not write the home-screen widget snapshot.");
            }
            finally
            {
                Interlocked.Exchange(ref _loopRunning, 0);
            }
        });
    }

    private async Task RefreshAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (!_session.IsReady)
            {
                await _session.LoadAsync();
            }

            var isSignedIn = _session.IsLoggedIn;

            IReadOnlyList<DailyItem> dailies = [];
            if (isSignedIn)
            {
                var snapshot = await _board.GetSnapshotAsync();
                dailies = snapshot.Dailies;
            }

            var payload = new TodayDailiesWidgetSnapshot(isSignedIn, dailies);
            WriteSnapshot(payload);
        }
        finally
        {
            _gate.Release();
        }

#if ANDROID
        TodayDailiesWidgetRenderer.RefreshAll();
#endif
    }

    private static void WriteSnapshot(TodayDailiesWidgetSnapshot payload)
    {
        var path = SnapshotPath;
        var json = SharedJson.Serialize(payload);
        var temp = path + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, path, overwrite: true);
    }

    public void Dispose()
    {
        _board.Mutated -= OnBoardChanged;
        _session.Changed -= OnBoardChanged;
        _remoteRefresh?.UnregisterForRemoteRefresh(OnRemoteRefreshedAsync);
        _gate.Dispose();
    }
}
