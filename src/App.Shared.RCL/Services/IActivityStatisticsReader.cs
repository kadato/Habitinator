using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services;

public interface IActivityStatisticsReader
{
    Task<ActivityDashboardDto> GetDashboardAsync(string? periodKey, string? tag = null,
        CancellationToken cancellationToken = default);

    Task<DailyContributionsViewDto> GetDailyContributionsAsync(string? periodKey, string? tag = null,
        CancellationToken cancellationToken = default);

    Task<HabitContributionsViewDto> GetHabitContributionsAsync(string? periodKey, string? tag = null,
        CancellationToken cancellationToken = default);

    Task<ActivityOverviewDto> GetOverviewAsync(string? periodKey, string? tag = null,
        CancellationToken cancellationToken = default);

    Task<ActivityDayDetailDto> GetActivityDayDetailAsync(DateOnly day, string? tag = null,
        CancellationToken cancellationToken = default);

    bool TryGetCachedOverview(string? periodKey, string? tag, out ActivityOverviewDto? overview)
    {
        overview = null;
        return false;
    }

    bool TryGetCachedDashboard(string? periodKey, string? tag, out ActivityDashboardDto? dashboard)
    {
        dashboard = null;
        return false;
    }

    bool TryGetCachedDailyContributions(string? periodKey, string? tag, out DailyContributionsViewDto? view)
    {
        view = null;
        return false;
    }

    bool TryGetCachedHabitContributions(string? periodKey, string? tag, out HabitContributionsViewDto? view)
    {
        view = null;
        return false;
    }

    void InvalidateCache()
    {
    }

    /// <summary>
    ///     Marks cached entries as needing background revalidation on the next read
    ///     without erasing the stale snapshots used for instant UI painting.
    /// </summary>
    void MarkStale() => InvalidateCache();

    /// <summary>
    ///     Optimistically patches cached statistics in memory after a local board or
    ///     timer action so switching to Statistics reflects the change immediately.
    /// </summary>
    void ApplyOptimisticActivity(
        Models.ActivityEventType eventType,
        Guid? boardItemId,
        DateOnly localDay,
        int? durationSeconds = null)
    {
    }

    /// <summary>
    ///     Compares the server's activity cursor with the last one seen and clears cached
    ///     views only when the event log changed.
    /// </summary>
    Task ReconcileAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    void InvalidateForTags(IEnumerable<string>? tags)
    {
        InvalidateCache();
    }

    void InvalidateForItem(BoardItem item)
    {
        InvalidateForTags(BoardTagUtil.ParseTags(item.Tags));
    }
}
