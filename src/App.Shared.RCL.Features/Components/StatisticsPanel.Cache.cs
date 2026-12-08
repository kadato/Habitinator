#pragma warning disable S1144, S4487, S2325, IDE0051, IDE0052, S8949, S6966, IDE0011, CA1859 // Unused/private members are used by the Razor markup part. Flagged methods use services injected there.
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using MudBlazor;

namespace App.Shared.RCL.Components;

/// <summary>Restores persisted or cached statistics so the page paints before the network answers.</summary>
public partial class StatisticsPanel
{
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "PersistentComponentState 11.0 exposes only the JSON overloads. StatisticsDashboardState is rooted in TrimmerRoots.xml.")]
    private StatisticsDashboardState? TakeRestoredDashboardState()
        => ApplicationState.TryTakeFromJson<StatisticsDashboardState>(OverviewStateKey, out var restored) ? restored : null;

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "PersistentComponentState 11.0 exposes only the JSON overloads. StatisticsDashboardState is rooted in TrimmerRoots.xml.")]
    private void PersistDashboardState(StatisticsDashboardState state)
        => ApplicationState.PersistAsJson(OverviewStateKey, state);

    private bool TryRestoreInitialOverview()
    {
        var restored = TakeRestoredDashboardState();
        if (restored is not null)
        {
            ApplyDashboard(restored.Dashboard);
            _periodOptions = restored.PeriodOptions;
            _loading = false;
        }

        // The local mirror keeps the whole overview from an earlier visit, so a repeat
        // visit paints the grids instantly even though the payload carries only the
        // dashboard. Take the grids from the cache and the dashboard from the payload.
        if (Stats.TryGetCachedOverview(_selectedPeriodKey, string.IsNullOrEmpty(_tagFilter) ? null : _tagFilter, out var cached) && cached is not null)
        {
            if (restored is null)
            {
                ApplyOverview(cached);
            }
            else
            {
                ApplyDailyContributions(cached.DailyContributions);
                ApplyHabitContributions(cached.HabitContributions);
            }

            _loading = false;
            _loadingDailies = false;
            _loadingHabits = false;
            return true;
        }

        if (restored is not null)
        {
            // The grids are not in the payload. The load below paints them.
            _loadingDailies = true;
            _loadingHabits = true;
            return true;
        }

        return false;
    }

    private async Task HandleInitErrorAsync(Exception ex)
    {
        if (_data != null)
        {
            await SafeNotifyAsync(Loc.Stats["Offline: showing last available stats."], Severity.Warning);
            return;
        }

        if (await TryApplyOfflineOverviewAsync(_selectedPeriodKey, _tagFilter))
        {
            await SafeNotifyAsync(Loc.Stats["Offline: showing locally computed stats."], Severity.Warning);
            return;
        }

        _error = ex.Message;
        await SafeNotifyAsync(Loc.Stats["Couldn't load stats. Try again."], Severity.Error);
    }

    private async Task<bool> TryApplyOfflineOverviewAsync(string periodKey, string? tagFilter, Task<Dictionary<Guid, int>>? streaksTask = null)
    {
        var tag = string.IsNullOrEmpty(tagFilter) ? null : tagFilter;
        var fallback = await OfflineStats.TryBuildOverviewAsync(periodKey, tag);
        if (fallback is null)
        {
            return false;
        }

        ApplyOverview(fallback);
        if (streaksTask != null)
        {
            await ApplyBestStreakAsync(streaksTask);
        }
        return true;
    }

    private async Task SafeNotifyAsync(string message, Severity severity)
    {
        try
        {
            await Notifier.NotifyAsync(message, severity);
        }
        catch (Exception notifyEx)
        {
            LogFallback(notifyEx, "Best-effort toast failed; fallback already rendered.");
        }
    }

    private Task PersistStatisticsData()
    {
        if (_data is not null)
        {
            PersistDashboardState(new StatisticsDashboardState(_data, _periodOptions ?? []));
        }
        return Task.CompletedTask;
    }

    private async Task<bool> PaintCachedStateIfAvailableAsync(string periodKey, string? tag, Task<Dictionary<Guid, int>> streaksTask)
    {
        // A cached overview paints the hero and all grids instantly. The load below
        // then revalidates over the network so a check-in never paints stale.
        if (Stats.TryGetCachedOverview(periodKey, tag, out var cachedOverview) && cachedOverview is not null)
        {
            if (ReferenceEquals(cachedOverview, _appliedOverview))
            {
                _loading = false;
                _loadingDailies = false;
                _loadingHabits = false;
                if (await ApplyBestStreakAsync(streaksTask))
                {
                    await InvokeAsync(StateHasChanged);
                }
                return true;
            }

            ApplyOverview(cachedOverview);
            await MarkCachePaintedAsync(streaksTask);
            return true;
        }

        // A cached dashboard with cached contributions paints instantly. The same revalidation runs below.
        if (TryGetCachedDashboardParts(periodKey, tag) is { } cached)
        {
            ApplyDashboard(cached.Dashboard);
            ApplyDailyContributions(cached.Daily);
            ApplyHabitContributions(cached.Habit);
            await MarkCachePaintedAsync(streaksTask);
            return true;
        }

        return false;
    }

    private (ActivityDashboardDto Dashboard, DailyContributionsViewDto Daily, HabitContributionsViewDto Habit)? TryGetCachedDashboardParts(string periodKey, string? tag)
    {
        if (!Stats.TryGetCachedDashboard(periodKey, tag, out var cachedDashboard) || cachedDashboard is null)
        {
            return null;
        }

        if (!Stats.TryGetCachedDailyContributions(periodKey, tag, out var cachedDaily) || cachedDaily is null)
        {
            return null;
        }

        if (!Stats.TryGetCachedHabitContributions(periodKey, tag, out var cachedHabit) || cachedHabit is null)
        {
            return null;
        }

        return (cachedDashboard, cachedDaily, cachedHabit);
    }

    private async Task<bool> PaintLocalStateIfAvailableAsync(
        string periodKey,
        string? tag,
        Task<Dictionary<Guid, int>> streaksTask)
    {
        // The local event log and local board mirror are available without a network
        // round trip. Paint them before the server read so the page is never empty on
        // a cold cache. The server read remains authoritative and replaces this view.
        var local = await OfflineStats.TryBuildOverviewAsync(periodKey, tag);
        if (local is null
            || (local.Dashboard.TotalEvents == 0
                && local.DailyContributions.Graphs.Count == 0
                && local.HabitContributions.Graphs.Count == 0))
        {
            return false;
        }

        ApplyOverview(local);
        await MarkCachePaintedAsync(streaksTask);
        return true;
    }

    private async Task MarkCachePaintedAsync(Task<Dictionary<Guid, int>> streaksTask)
    {
        _loading = false;
        _loadingDailies = false;
        _loadingHabits = false;
        await ApplyBestStreakAsync(streaksTask);
        await InvokeAsync(StateHasChanged);
    }

    private async Task<bool> ApplyBestStreakAsync(Task<Dictionary<Guid, int>> streaksTask)
    {
        try
        {
            var streaks = await streaksTask;
            var prevDays = _bestStreakDays;
            var prevTitle = _bestStreakTitle;
            _bestStreakDays = 0;
            _bestStreakTitle = null;
            if (_dailyView is not null)
            {
                foreach (var graph in _dailyView.Graphs)
                {
                    var longest = graph.LongestStreak;
                    if (longest <= 0 && streaks.TryGetValue(graph.BoardItemId, out var current))
                    {
                        longest = current;
                    }

                    if (longest > _bestStreakDays)
                    {
                        _bestStreakDays = longest;
                        _bestStreakTitle = graph.Title;
                    }
                }
            }

            return _bestStreakDays != prevDays || !string.Equals(_bestStreakTitle, prevTitle, StringComparison.Ordinal);
        }
        catch (Exception)
        {
            // Ignored. The KPI stays empty.
            return false;
        }
    }
}
