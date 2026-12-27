using System.Collections.Concurrent;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services.Board.Local;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace App.Shared.RCL.Services;

public sealed class OfflineActivityStatisticsProvider : IOfflineStatisticsProvider, IDisposable
{
    private readonly IServiceProvider _serviceProvider;
    private readonly IActivityEventStore _eventStore;
    private readonly ILogger<OfflineActivityStatisticsProvider> _logger;
    private readonly ConcurrentDictionary<string, ActivityOverviewDto> _overviewCache = new();
    private readonly ConcurrentDictionary<string, int> _overviewEventCount = new();
    private readonly ConcurrentDictionary<string, long> _overviewEventVersion = new();
    private readonly ConcurrentDictionary<string, int> _overviewBoardHash = new();
    private readonly ConcurrentDictionary<string, DateOnly> _overviewDay = new();

    public OfflineActivityStatisticsProvider(
        IServiceProvider serviceProvider,
        IActivityEventStore eventStore,
        ILogger<OfflineActivityStatisticsProvider> logger)
    {
        _serviceProvider = serviceProvider;
        _eventStore = eventStore;
        _logger = logger;
        _eventStore.Appended += OnEventAppended;
    }

    public void Dispose()
    {
        _eventStore.Appended -= OnEventAppended;
    }

    private void OnEventAppended(object? sender, UserActivityEventRecord record)
    {
        // Invalidate every cached overview. The range check that this replaced needed a synchronous
        // preference read on the event thread, which could deadlock the UI in WASM and MAUI. A
        // recompute is cheap next to serving statistics that no longer match the event log.
        ClearOverviewCache();
    }

    private void ClearOverviewCache()
    {
        _overviewCache.Clear();
        _overviewEventCount.Clear();
        _overviewEventVersion.Clear();
        _overviewBoardHash.Clear();
        _overviewDay.Clear();
    }

    private void RemoveOverviewEntry(string key)
    {
        _overviewCache.TryRemove(key, out _);
        _overviewEventCount.TryRemove(key, out _);
        _overviewEventVersion.TryRemove(key, out _);
        _overviewBoardHash.TryRemove(key, out _);
        _overviewDay.TryRemove(key, out _);
    }

    public async Task<ActivityOverviewDto> BuildOverviewAsync(string? periodKey, string? tag, CancellationToken cancellationToken = default)
    {
        var userKey = await GetActiveUserKeyAsync(cancellationToken) ?? string.Empty;
        var cacheKey = $"{userKey}|{periodKey}|{tag}";
        var snapshotTask = GetBoardSnapshotAsync(cancellationToken);
        var dayTask = GetTodayAndDayStartAsync(cancellationToken);

        IReadOnlyList<UserActivityEventRecord> allEvents;
        BoardSnapshot snapshot;
        DateOnly today;
        TimeSpan? dayStart;
        IUserTimeZoneService? timeZone;
        int boardHash;
        long? localStoreVersion = null;

        if (_eventStore is LocalActivityEventStore localStore)
        {
            await Task.WhenAll(snapshotTask, dayTask);
            snapshot = await snapshotTask;
            (today, dayStart, timeZone) = await dayTask;
            boardHash = ComputeBoardHash(snapshot);
            localStoreVersion = localStore.Version;

            if (_overviewCache.TryGetValue(cacheKey, out var cached) &&
                _overviewEventVersion.TryGetValue(cacheKey, out var cachedVersion) && cachedVersion == localStoreVersion &&
                _overviewBoardHash.TryGetValue(cacheKey, out var cachedHash) && cachedHash == boardHash &&
                _overviewDay.TryGetValue(cacheKey, out var cachedDay) && cachedDay == today)
            {
                return cached;
            }

            localStoreVersion = localStore.Version;
            allEvents = await _eventStore.GetAllAsync(cancellationToken);
        }
        else
        {
            var eventsTask = _eventStore.GetAllAsync(cancellationToken);
            await Task.WhenAll(snapshotTask, eventsTask, dayTask);
            snapshot = await snapshotTask;
            allEvents = await eventsTask;
            (today, dayStart, timeZone) = await dayTask;
            boardHash = ComputeBoardHash(snapshot);

            if (_overviewCache.TryGetValue(cacheKey, out var cached) &&
                _overviewEventCount.TryGetValue(cacheKey, out var cachedCount) && cachedCount == allEvents.Count &&
                _overviewBoardHash.TryGetValue(cacheKey, out var cachedHash) && cachedHash == boardHash &&
                _overviewDay.TryGetValue(cacheKey, out var cachedDay) && cachedDay == today)
            {
                return cached;
            }
        }

        var eventCount = allEvents.Count;

        var overview = await Task.Run(() =>
        {
            var periodOptions = ActivityStatisticsCalculator.BuildPeriodOptions(today, allEvents, timeZone, dayStart);
            var (key, start, end) = ActivityStatisticsCalculator.ResolveActivityPeriod(periodKey, today, periodOptions);

            var fromUtc = start.AddDays(-1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            var toUtc = end.AddDays(2).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            var filteredEvents = FilterEvents(allEvents, fromUtc, toUtc, tag, snapshot);

            var availableTags = GetDistinctTags(snapshot);

            var dashboard = ActivityStatisticsCalculator.BuildDashboard(filteredEvents, key, start, end, today, timeZone, dayStart) with { AvailableTags = availableTags };

            var dailyItems = GetDailyItems(snapshot, timeZone, today);
            var dailyResult = ActivityStatisticsCalculator.BuildDailyContributions(
                filteredEvents,
                dailyItems,
                new ContributionsRangeContext(key, periodOptions, start, end, today, timeZone, dayStart));

            var habitItems = GetHabitItems(snapshot, timeZone, today);
            var habitResult = ActivityStatisticsCalculator.BuildHabitContributions(
                filteredEvents,
                habitItems,
                new ContributionsRangeContext(key, periodOptions, start, end, today, timeZone, dayStart));

            return new ActivityOverviewDto(dashboard, dailyResult, habitResult);
        }, cancellationToken);
        _overviewCache[cacheKey] = overview;
        _overviewEventCount[cacheKey] = eventCount;
        if (localStoreVersion is { } version)
        {
            _overviewEventVersion[cacheKey] = version;
        }
        _overviewBoardHash[cacheKey] = boardHash;
        _overviewDay[cacheKey] = today;
        return overview;
    }

    public async Task<ActivityOverviewDto?> TryBuildOverviewAsync(string? periodKey, string? tag, CancellationToken cancellationToken = default)
    {
        try
        {
            return await BuildOverviewAsync(periodKey, tag, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Offline statistics fallback failed.");
            return null;
        }
    }

    public async Task<ActivityDashboardDto> BuildDashboardAsync(string? periodKey, string? tag, CancellationToken cancellationToken = default)
    {
        var overview = await BuildOverviewAsync(periodKey, tag, cancellationToken);
        return overview.Dashboard;
    }

    public async Task<DailyContributionsViewDto> BuildDailyContributionsAsync(string? periodKey, string? tag, CancellationToken cancellationToken = default)
    {
        var overview = await BuildOverviewAsync(periodKey, tag, cancellationToken);
        return overview.DailyContributions;
    }

    public async Task<HabitContributionsViewDto> BuildHabitContributionsAsync(string? periodKey, string? tag, CancellationToken cancellationToken = default)
    {
        var overview = await BuildOverviewAsync(periodKey, tag, cancellationToken);
        return overview.HabitContributions;
    }

    public async Task<ActivityDayDetailDto> BuildDayDetailAsync(DateOnly day, string? tag, CancellationToken cancellationToken = default)
    {
        var fromUtc = day.AddDays(-1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var toUtc = day.AddDays(2).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        var snapshotTask = GetBoardSnapshotAsync(cancellationToken);
        var eventsTask = _eventStore.GetInRangeAsync(fromUtc, toUtc, cancellationToken);
        var dayTask = GetTodayAndDayStartAsync(cancellationToken);
        await Task.WhenAll(snapshotTask, eventsTask, dayTask);

        var snapshot = await snapshotTask;
        var rangeEvents = await eventsTask;
        var (_, dayStart, timeZone) = await dayTask;

        var filtered = FilterEvents(rangeEvents, fromUtc, toUtc, tag, snapshot)
            .Where(e => DailySchedule.LocalDay(e.OccurredAtUtc, timeZone, dayStart) == day)
            .ToList();

        var titles = AllItems(snapshot)
            .ToDictionary(b => b.Id, b => b.Title);

        return ActivityStatisticsCalculator.BuildDayDetail(day, filtered, titles, timeZone, dayStart);
    }

    private bool TryGetDirectService<T>(out T? service) where T : class
    {
        try
        {
            service = _serviceProvider.GetService<T>();
            return true;
        }
        catch (InvalidOperationException)
        {
            service = null;
            return false;
        }
    }

    private async Task<BoardSnapshot> GetBoardSnapshotAsync(CancellationToken cancellationToken)
    {
        // LocalFirstBoardDataService shares our lifetime. It is scoped in WASM and
        // singleton in MAUI. Reading it directly hits the warm snapshot cache without
        // creating a child scope or a second IndexedDbBoardLocalStore.
        if (TryGetDirectService<LocalFirstBoardDataService>(out var localBoard) && localBoard is not null)
        {
            return await GetBoardSnapshotCoreAsync(localBoard, cancellationToken);
        }

        if (TryGetDirectService<IBoardReadService>(out var directBoard) && directBoard is not null)
        {
            return await GetBoardSnapshotCoreAsync(directBoard, cancellationToken);
        }

        try
        {
            await using var scope = _serviceProvider.CreateAsyncScope();
            var boardData = scope.ServiceProvider.GetRequiredService<IBoardReadService>();
            return await GetBoardSnapshotCoreAsync(boardData, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Snapshot failed, serve an empty board rather than failing the statistics page.
            _logger.LogWarning(ex, "Could not load the board snapshot for offline statistics.");
            return new BoardSnapshot([], [], []);
        }
    }

    private async Task<BoardSnapshot> GetBoardSnapshotCoreAsync(IBoardReadService board, CancellationToken cancellationToken)
    {
        try
        {
            if (board.TryGetCachedSnapshot(out var warm) && warm is not null)
            {
                return warm;
            }

            return await board.GetSnapshotAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not load the board snapshot for offline statistics.");
            return new BoardSnapshot([], [], []);
        }
    }

    private async Task<string?> GetActiveUserKeyAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (TryGetDirectService<ICurrentUserKeyProvider>(out var directUsers))
            {
                return directUsers is null ? null : await directUsers.GetUserKeyAsync(cancellationToken);
            }

            await using var scope = _serviceProvider.CreateAsyncScope();
            var users = scope.ServiceProvider.GetService<ICurrentUserKeyProvider>();
            return users is null ? null : await users.GetUserKeyAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not resolve the activity user key for the offline statistics cache.");
            return null;
        }
    }

    private async Task<(DateOnly Today, TimeSpan? DayStart, IUserTimeZoneService? TimeZone)> GetTodayAndDayStartAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (TryGetDirectService<IUserTimeZoneService>(out var directTimeZone)
                && TryGetDirectService<IUserDayService>(out var directUserDay)
                && TryGetDirectService<IUserPreferencesService>(out var directPrefs))
            {
                return await ResolveTodayAndDayStartAsync(directTimeZone, directUserDay, directPrefs, cancellationToken);
            }

            await using var scope = _serviceProvider.CreateAsyncScope();
            var timeZone = scope.ServiceProvider.GetService<IUserTimeZoneService>();
            var userDay = scope.ServiceProvider.GetService<IUserDayService>();
            var prefsService = scope.ServiceProvider.GetService<IUserPreferencesService>();
            return await ResolveTodayAndDayStartAsync(timeZone, userDay, prefsService, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Fall back to the UTC day when preferences or the timezone are unavailable.
            _logger.LogDebug(ex, "Could not load user preferences for offline statistics day boundaries.");
        }

        return (DateOnly.FromDateTime(DateTime.UtcNow), null, null);
    }

    private static async Task<(DateOnly Today, TimeSpan? DayStart, IUserTimeZoneService? TimeZone)> ResolveTodayAndDayStartAsync(
        IUserTimeZoneService? timeZone,
        IUserDayService? userDay,
        IUserPreferencesService? prefsService,
        CancellationToken cancellationToken)
    {
        if (userDay is not null)
        {
            await userDay.InitializeAsync(cancellationToken);
            return (userDay.Today, userDay.DayStartLocalTime, timeZone);
        }

        if (timeZone != null && prefsService != null)
        {
            var prefs = await prefsService.GetFastAsync(cancellationToken);
            var today = DailySchedule.LocalToday(timeZone, prefs.DayStartLocalTime);
            return (today, prefs.DayStartLocalTime, timeZone);
        }

        if (timeZone != null)
        {
            var today = DailySchedule.LocalToday(timeZone);
            return (today, null, timeZone);
        }

        return (DateOnly.FromDateTime(DateTime.UtcNow), null, null);
    }

    private static IReadOnlyList<UserActivityEventRecord> FilterEvents(IReadOnlyList<UserActivityEventRecord> all, DateTimeOffset fromUtc, DateTimeOffset toUtc, string? tag, BoardSnapshot snapshot)
    {
        var allowedIds = GetAllowedIdsForTag(tag, snapshot);
        return [.. all.Where(e => e.OccurredAtUtc >= fromUtc && e.OccurredAtUtc < toUtc && (allowedIds == null || (e.BoardItemId != null && allowedIds.Contains(e.BoardItemId.Value))))];
    }

    private static HashSet<Guid>? GetAllowedIdsForTag(string? tag, BoardSnapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return null;
        }

        var wanted = tag.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (wanted.Length == 0)
        {
            return null;
        }

        HashSet<string> wantedSet = new(wanted, StringComparer.OrdinalIgnoreCase);
        var matched = AllItems(snapshot)
            .Where(b => BoardTagUtil.ParseTags(b.Tags).Any(t => wantedSet.Contains(t)))
            .Select(b => b.Id)
            .ToHashSet();

        return matched;
    }

    private static IReadOnlyList<string> GetDistinctTags(BoardSnapshot snapshot)
    {
        HashSet<string> set = new(AllItems(snapshot).SelectMany(b => BoardTagUtil.ParseTags(b.Tags)), StringComparer.OrdinalIgnoreCase);
        return [.. set.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)];
    }

    private static IEnumerable<BoardItem> AllItems(BoardSnapshot snapshot) =>
        snapshot.Habits.Cast<BoardItem>().Concat(snapshot.Dailies).Concat(snapshot.Todos);

    private static IReadOnlyList<DailyItemStatsDto> GetDailyItems(
        BoardSnapshot snapshot,
        IUserTimeZoneService? timeZone,
        DateOnly today)
    {
        return [.. snapshot.Dailies.Select(b => new DailyItemStatsDto(
            b.Id,
            b.Title,
            b.DailyStartDate,
            b.CreatedAtUtc is { } c ? DateOnly.FromDateTime(ToLocal(timeZone, c).DateTime) : today,
            b.DailyRepeat,
            b.DailyRepeatInterval < 1 ? 1 : Math.Min(999, b.DailyRepeatInterval),
            DailyWeekdays.Normalize(b.DailyWeekdays),
            b.DailyLastCompletedOn))];
    }

    private static IReadOnlyList<HabitItemStatsDto> GetHabitItems(
        BoardSnapshot snapshot,
        IUserTimeZoneService? timeZone,
        DateOnly today)
    {
        return [.. snapshot.Habits.Select(b => new HabitItemStatsDto(
            b.Id,
            b.Title,
            b.CreatedAtUtc is { } c ? DateOnly.FromDateTime(ToLocal(timeZone, c).DateTime) : today,
            b.TargetCount,
            b.ResetPeriod,
            HabitSchedule.Normalize(b.HabitWeekdays)))];
    }

    private static DateTimeOffset ToLocal(IUserTimeZoneService? timeZone, DateTimeOffset instant) =>
        timeZone is { IsDetected: true } ? timeZone.ConvertToLocal(instant) : instant;

    private static int ComputeBoardHash(BoardSnapshot snapshot)
    {
        unchecked
        {
            var hash = 17;
            hash = hash * 31 + snapshot.Habits.Count;
            hash = hash * 31 + snapshot.Dailies.Count;
            hash = hash * 31 + snapshot.Todos.Count;
            foreach (var b in AllItems(snapshot))
            {
                hash = hash * 31 + b.Id.GetHashCode();
                if (b.Tags != null)
                {
                    hash = hash * 31 + b.Tags.GetHashCode(StringComparison.Ordinal);
                }

                hash = hash * 31 + b.Title.GetHashCode(StringComparison.Ordinal);
                hash = hash * 31 + (b switch
                {
                    DailyItem daily => daily.IsCompleted.GetHashCode(),
                    TodoItem todo => todo.IsCompleted.GetHashCode(),
                    _ => 0
                });
                hash = hash * 31 + (b switch
                {
                    HabitItem habit => habit.Counter,
                    DailyItem daily => daily.Counter,
                    _ => 0
                });
                hash = hash * 31 + (b is HabitItem { } habitItem ? habitItem.NegativeCounter : 0);
                hash = hash * 31 + (b is DailyItem { } dailyItem ? dailyItem.DailyLastCompletedOn?.DayNumber ?? 0 : 0);
                hash = hash * 31 + (b.CreatedAtUtc?.ToUniversalTime().Ticks).GetHashCode();
                switch (b)
                {
                    case HabitItem habit:
                        hash = hash * 31 + habit.TargetCount.GetHashCode();
                        hash = hash * 31 + (int)habit.ResetPeriod;
                        hash = hash * 31 + HabitSchedule.Normalize(habit.HabitWeekdays);
                        break;
                    case DailyItem daily:
                        hash = hash * 31 + (daily.DailyStartDate?.DayNumber ?? 0);
                        hash = hash * 31 + (int)daily.DailyRepeat;
                        hash = hash * 31 + daily.DailyRepeatInterval;
                        hash = hash * 31 + DailyWeekdays.Normalize(daily.DailyWeekdays);
                        break;
                }
            }

            return hash;
        }
    }

    public void InvalidateForTags(IEnumerable<string>? tags)
    {
        if (tags == null || !tags.Any())
        {
            ClearOverviewCache();
            return;
        }

        var tagSet = new HashSet<string>(tags.SelectMany(t => BoardTagUtil.ParseTags(t)), StringComparer.OrdinalIgnoreCase);
        foreach (var key in _overviewCache.Keys.ToList())
        {
            var parts = key.Split('|');
            var cachedTag = parts.Length > 2 ? parts[2] : null;
            if (string.IsNullOrEmpty(cachedTag))
            {
                RemoveOverviewEntry(key);
            }
            else
            {
                var cachedTags = new HashSet<string>(BoardTagUtil.ParseTags(cachedTag), StringComparer.OrdinalIgnoreCase);
                if (cachedTags.Overlaps(tagSet))
                {
                    RemoveOverviewEntry(key);
                }
            }
        }
    }
}
