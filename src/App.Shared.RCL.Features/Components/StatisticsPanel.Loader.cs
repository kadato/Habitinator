#pragma warning disable S1144, S4487, S2325, IDE0051, IDE0052, S8949, S6966, IDE0011, CA1859 // Unused/private members are used by the Razor markup part. Flagged methods use services injected there.
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using MudBlazor;

namespace App.Shared.RCL.Components;

/// <summary>The statistics load pipeline: cache paint, network revalidation, and failure fallbacks.</summary>
public partial class StatisticsPanel
{
    private async Task LoadStatisticsAsync(string periodKey)
    {
        var version = ++_loadVersion;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var loadToken = _loadCts.Token;
        var tag = PrepareLoadState();
        var streaksTask = BoardData.GetStreakMapAsync(loadToken);

        var paintedFromCache = await PaintCachedStateIfAvailableAsync(periodKey, tag, streaksTask);
        if (!paintedFromCache && _data is null)
        {
            await PaintLocalStateIfAvailableAsync(periodKey, tag, streaksTask);
        }

        try
        {
            await RevalidateFromNetworkAsync(periodKey, tag, version, streaksTask, loadToken);
        }
        catch (OperationCanceledException) when (loadToken.IsCancellationRequested || version != _loadVersion)
        {
            // Superseded by a newer load or disposal. Ignore.
            ObserveFaults(streaksTask);
        }
        catch (Exception dex)
        {
            if (version == _loadVersion)
            {
                await HandleLoadErrorAsync(dex, periodKey, tag, streaksTask);
            }
        }
        finally
        {
            if (version == _loadVersion)
            {
                _loadingDailies = false;
                _loadingHabits = false;
            }
        }
    }

    private string? PrepareLoadState()
    {
        _heatmapToday = UserDay.Today;
        _visibleConsistencyCount = InitialVisibleConsistencyCount;
        if (_dailyView is null)
        {
            _loadingDailies = true;
        }

        _dailyError = null;
        if (_habitView is null)
        {
            _loadingHabits = true;
        }

        _habitError = null;
        return string.IsNullOrEmpty(_tagFilter) ? null : _tagFilter;
    }

    private async Task RevalidateFromNetworkAsync(string periodKey, string? tag, int version, Task<Dictionary<Guid, int>> streaksTask, CancellationToken loadToken)
    {
        // One read fills the hero and both grids. The overview endpoint builds all
        // three views in one pass, so separate reads only add round trips and queries.
        ActivityOverviewDto overview;
        try
        {
            overview = await Stats.GetOverviewAsync(periodKey, tag, loadToken);
        }
        catch (Exception ex)
        {
            // Keep the inline fallback for parts that were not painted from cache.
            if (_dailyView is null)
            {
                _dailyError = ex.Message;
            }

            if (_habitView is null)
            {
                _habitError = ex.Message;
            }

            throw;
        }

        if (version != _loadVersion || _disposed)
        {
            return;
        }

        if (ReferenceEquals(overview, _appliedOverview))
        {
            _loading = false;
            _loadingDailies = false;
            _loadingHabits = false;
            if (await ApplyBestStreakAsync(streaksTask))
            {
                await InvokeAsync(StateHasChanged);
            }
            return;
        }

        ApplyOverview(overview);
        _loading = false;
        _loadingDailies = false;
        _loadingHabits = false;
        await ApplyBestStreakAsync(streaksTask);
        await InvokeAsync(StateHasChanged);
    }

    private async Task HandleLoadErrorAsync(Exception dex, string periodKey, string? tag, Task<Dictionary<Guid, int>> streaksTask)
    {
        if (await TryApplyOfflineOverviewAsync(periodKey, tag, streaksTask))
        {
            await SafeNotifyAsync(Loc.Stats["Offline: showing locally computed stats."], Severity.Warning);
            return;
        }

        if (_data != null)
        {
            await SafeNotifyAsync(Loc.Stats["Couldn't refresh. Showing saved."], Severity.Warning);
            return;
        }

        _error = dex.Message;
        _dailyError = dex.Message;
        _habitError = dex.Message;
        _data = null;
        _dailyView = null;
        _habitView = null;
        _periodOptions = null;
        _cellIndex = [];
        _dailyCellIndices.Clear();
        _habitCellIndices.Clear();
        _dailyRatioCache.Clear();
        await SafeNotifyAsync(Loc.Stats["Couldn't load stats. Try again."], Severity.Error);
    }

    private async Task OnStatsPeriodChanged(string? periodKey)
    {
        var newPeriod = string.IsNullOrEmpty(periodKey) ? DailyGraphPeriods.Rolling370Days : periodKey;
        if (newPeriod == _selectedPeriodKey)
        {
            return;
        }

        _selectedPeriodKey = newPeriod;
        await RefreshAsync(() => LoadStatisticsAsync(_selectedPeriodKey));
    }

    private async Task RefreshAsync(Func<Task> load, bool force = false)
    {
        if (_loading && !force)
        {
            return;
        }

        _periodBusy = true;
        _error = null;
        _dailyError = null;
        try
        {
            await load();
        }
        catch (Exception ex)
        {
            _error = ex.Message;
            try
            {
                await Notifier.NotifyAsync(Loc.Stats["Couldn't refresh. Try again."], Severity.Error);
            }
            catch (Exception notifyEx)
            {
                LogFallback(notifyEx, "Best-effort toast failed; fallback already rendered.");
            }
        }
        finally
        {
            _periodBusy = false;
        }
    }

    /// <summary>
    ///     Reloads stats after a stats dialog reports a mutation. A view-only close
    ///     skips the sync, the cache wipe, and the reload so the exit animation stays
    ///     cheap. The scroll snap is suppressed so the grids keep their position.
    /// </summary>
    private async Task RefreshAfterDialogAsync()
    {
        _shouldScrollToEnd = false;

        // Paint the locally updated optimistic and cached stats first without a network
        // fetch. Wait for the outbox drain to deliver the check-in, then run one
        // authoritative network revalidation instead of two overlapping fetches.
        var tag = string.IsNullOrEmpty(_tagFilter) ? null : _tagFilter;
        if (Stats.TryGetCachedOverview(_selectedPeriodKey, tag, out var cachedOverview)
            && cachedOverview is not null
            && !ReferenceEquals(cachedOverview, _appliedOverview))
        {
            ApplyOverview(cachedOverview);
            await InvokeAsync(StateHasChanged);
        }

        await DrainBoardSyncAsync();

        try
        {
            Stats.MarkStale();
        }
        catch
        {
            // Best-effort cleanup. The forced reload already reads fresh data.
        }

        await RefreshAsync(() => LoadStatisticsAsync(_selectedPeriodKey), force: true);
    }

    /// <summary>
    ///     Marks already-started reads as observed, so a discarded result on a stale load
    ///     or a failed sibling read does not raise an unobserved task exception.
    /// </summary>
    private static void ObserveFaults(params Task[] tasks)
    {
        foreach (var t in tasks)
        {
            _ = t.ContinueWith(
                static inner => _ = inner.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    /// <summary>Tries an immediate sync and reports whether it completed.</summary>
    private async Task<bool> DrainBoardSyncAsync()
    {
        // Data saver paused automatic sync, so the change waits in the outbox.
        // The user sends it with Sync now or by resuming automatic sync.
        if (BoardSync.IsPaused)
        {
            return false;
        }

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await SyncRequestor.SyncNowAsync(cts.Token);
            return true;
        }
        catch
        {
            // If offline or slow, the periodic sync delivers the change. Reads use last known data.
            return false;
        }
    }
}
