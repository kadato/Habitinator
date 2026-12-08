using System.Collections.Frozen;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Data;

using Microsoft.EntityFrameworkCore;

namespace App.Web.Services;

public sealed class ActivityStatisticsService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    IUserTimeZoneService timeZone,
    ActivityStatisticsCache cache)
{
    private async Task<(DateOnly Today, TimeSpan? DayStartLocalTime)> LoadAndCacheDayAsync(
        ApplicationDbContext db,
        ActivityStatisticsCache.UserCache userCache,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var (today, dayStart, tzOverride) = await UserDayContext.LoadFullAsync(db, userId, timeZone, cancellationToken);
        userCache.DayContext = (dayStart, tzOverride);
        return (today, dayStart);
    }

    private bool TryGetCachedToday(
        ActivityStatisticsCache.UserCache userCache,
        out DateOnly utcToday,
        out TimeSpan? dayStart)
    {
        if (userCache.DayContext is { } ctx)
        {
            timeZone.SetOverride(ctx.TimeZoneOverrideId);
            utcToday = DailySchedule.LocalToday(timeZone, ctx.DayStartLocalTime);
            dayStart = ctx.DayStartLocalTime;
            return true;
        }

        utcToday = default;
        dayStart = null;
        return false;
    }

    private Task<(DateOnly Today, TimeSpan? DayStartLocalTime)> TodayAndDayStartAsync(
        ApplicationDbContext db,
        Guid userId,
        CancellationToken cancellationToken) =>
        UserDayContext.LoadAsync(db, userId, timeZone, cancellationToken);

    /// <summary>
    ///     Returns a stable version of the user's activity log. Clients compare it before
    ///     clearing cached statistics, so a flush that adds nothing new keeps the cache.
    /// </summary>
    public async Task<ActivityStatsCursorDto> GetCursorAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var stats = await db.UserActivityEvents.AsNoTracking()
            .Where(e => e.UserId == userId)
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Count = g.Count(),
                LastEvent = g.Max(e => (DateTimeOffset?)e.OccurredAtUtc)
            })
            .FirstOrDefaultAsync(cancellationToken);
        var count = stats?.Count ?? 0;
        var lastEvent = stats?.LastEvent;
        var cursor = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{count}:{lastEvent?.UtcTicks ?? 0}");
        return new ActivityStatsCursorDto(cursor, count, lastEvent);
    }

    public async Task<ActivityDayDetailDto> GetActivityDayDetailAsync(
        Guid userId,
        DateOnly day,
        string? tag,
        CancellationToken cancellationToken = default)
    {
        var userCache = cache.GetOrCreate(userId);
        (DateOnly, string?) cacheKey = (day, tag);
        if (userCache.DayDetail.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var (_, dayStart) = await TodayAndDayStartAsync(db, userId, cancellationToken);

        // Query one day wider each side so boundary events are captured for any timezone offset,
        // then keep only rows that fall on the requested local day.
        var fromUtc = day.AddDays(-1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var toUtc = day.AddDays(2).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var allowedIds = await GetBoardItemIdsMatchingTagOrNullAsync(db, userId, tag, cancellationToken);

        var allRows = await EventsInRange(db, userId, fromUtc, toUtc, allowedIds)
            .OrderBy(e => e.OccurredAtUtc)
            .Select(e => new UserActivityEventRecord(e.OccurredAtUtc, e.EventType, e.BoardItemId, e.DurationSeconds, e.CustomLabel))
            .ToListAsync(cancellationToken);

        var rows = allRows
            .Where(e => DailySchedule.LocalDay(e.OccurredAtUtc, timeZone, dayStart) == day)
            .ToList();

        List<Guid> boardIds = [.. rows
            .Select(x => x.BoardItemId)
            .OfType<Guid>()
            .Distinct()];

        IReadOnlyDictionary<Guid, string> titles = boardIds.Count == 0
            ? FrozenDictionary<Guid, string>.Empty
            : await db.BoardItems.AsNoTracking()
                .Where(b => b.UserId == userId && boardIds.Contains(b.Id))
                .ToDictionaryAsync(b => b.Id, b => b.Title, cancellationToken);

        var result = ActivityStatisticsCalculator.BuildDayDetail(day, rows, titles, timeZone, dayStart);
        userCache.DayDetail.Set(cacheKey, result);
        return result;
    }

    public async Task<ActivityOverviewDto> GetOverviewAsync(
        Guid userId,
        string? periodKey,
        string? tag,
        CancellationToken cancellationToken = default)
    {
        var userCache = cache.GetOrCreate(userId);
        var normalizedPeriod = NormalizePeriodKey(periodKey);
        if (TryGetCachedToday(userCache, out var cachedToday, out _)
            && userCache.Overview.TryGetValue((normalizedPeriod, tag, cachedToday), out var cached))
        {
            return cached;
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var (utcToday, dayStart) = await LoadAndCacheDayAsync(db, userCache, userId, cancellationToken);
        (string?, string?, DateOnly) cacheKey = (normalizedPeriod, tag, utcToday);
        if (userCache.Overview.TryGetValue(cacheKey, out var cachedAfterLoad))
        {
            return cachedAfterLoad;
        }

        var periodOptions = await BuildDailyPeriodOptionsAsync(db, userId, utcToday, dayStart, cancellationToken);
        (var key, var rangeStart, var rangeEnd) =
            ActivityStatisticsCalculator.ResolveActivityPeriod(periodKey, utcToday, periodOptions);

        var fromUtc = rangeStart.AddDays(-1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var toUtc = rangeEnd.AddDays(2).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        var (availableTags, allowedIds) = await LoadTagFilterAsync(userId, tag, cancellationToken);

        var eventRows = await EventsInRange(db, userId, fromUtc, toUtc, allowedIds)
            .Select(e => new UserActivityEventRecord(e.OccurredAtUtc, e.EventType, e.BoardItemId, e.DurationSeconds, e.CustomLabel))
            .ToListAsync(cancellationToken);

        var itemQ = db.BoardItems.AsNoTracking()
            .Where(b => b.UserId == userId && b.DeletedAtUtc == null &&
                        (b.Section == BoardSection.Daily || b.Section == BoardSection.Habit));
        if (allowedIds is not null)
        {
            itemQ = itemQ.Where(b => allowedIds.Contains(b.Id));
        }

        var allItems = await itemQ
            .OrderBy(b => b.Title)
            .Select(b => new BoardItemRef(b.Id, b.Section, b.Title, b.DailyStartDate, b.CreatedAtUtc, b.DailyRepeatType, b.DailyRepeatInterval, b.DailyWeekdays, b.DailyLastCompletedOn, b.TargetCount, b.HabitWeekdays, b.ResetPeriod))
            .ToListAsync(cancellationToken);

        var builtDashboard = ActivityStatisticsCalculator.BuildDashboard(
            eventRows, key, rangeStart, rangeEnd, utcToday, timeZone, dayStart);
        var dashboardResult = builtDashboard with { AvailableTags = availableTags };

        var dailyResult = ActivityStatisticsCalculator.BuildDailyContributions(
            eventRows,
            BuildDailyItemStats(allItems),
            new ContributionsRangeContext(
                key,
                periodOptions,
                rangeStart,
                rangeEnd,
                utcToday,
                timeZone,
                dayStart));

        var habitResult = ActivityStatisticsCalculator.BuildHabitContributions(
            eventRows,
            BuildHabitItemStats(allItems),
            new ContributionsRangeContext(
                key,
                periodOptions,
                rangeStart,
                rangeEnd,
                utcToday,
                timeZone,
                dayStart));

        var overview = new ActivityOverviewDto(dashboardResult, dailyResult, habitResult);
        userCache.Overview.Set(cacheKey, overview);
        userCache.Dashboard.Set(cacheKey, dashboardResult);
        userCache.DailyContributions.Set(cacheKey, dailyResult);
        userCache.HabitContributions.Set(cacheKey, habitResult);

        return overview;
    }

    private async Task<(IReadOnlyList<string> AvailableTags, HashSet<Guid>? AllowedIds)> LoadTagFilterAsync(
        Guid userId,
        string? tag,
        CancellationToken cancellationToken)
    {
        await using var dbTags = await dbFactory.CreateDbContextAsync(cancellationToken);
        var availableTagsTask = GetDistinctTagsForUserAsync(dbTags, userId, cancellationToken);
        Task<HashSet<Guid>?> allowedIdsTask;
        ApplicationDbContext? dbIds = null;
        if (!string.IsNullOrWhiteSpace(tag))
        {
            dbIds = await dbFactory.CreateDbContextAsync(cancellationToken);
            allowedIdsTask = GetBoardItemIdsMatchingTagOrNullAsync(dbIds, userId, tag, cancellationToken);
        }
        else
        {
            allowedIdsTask = Task.FromResult<HashSet<Guid>?>(null);
        }

        HashSet<Guid>? allowedIds;
        IReadOnlyList<string> availableTags;
        try
        {
            await Task.WhenAll(availableTagsTask, allowedIdsTask);
            allowedIds = await allowedIdsTask;
            availableTags = await availableTagsTask;
        }
        finally
        {
            if (dbIds != null)
            {
                await dbIds.DisposeAsync();
            }
        }

        return (availableTags, allowedIds);
    }

    private List<DailyItemStatsDto> BuildDailyItemStats(IReadOnlyList<BoardItemRef> items)
    {
        return [.. items
            .Where(b => b.Section == BoardSection.Daily)
            .Select(b => new DailyItemStatsDto(
                b.Id,
                b.Title,
                b.DailyStartDate != null ? DateOnly.FromDateTime(b.DailyStartDate.Value) : null,
                DateOnly.FromDateTime(timeZone.ConvertToLocal(b.CreatedAtUtc).DateTime),
                Enum.IsDefined((DailyRepeatType)b.DailyRepeatType) ? (DailyRepeatType)b.DailyRepeatType : DailyRepeatType.Daily,
                b.DailyRepeatInterval < 1 ? 1 : Math.Min(999, b.DailyRepeatInterval),
                DailyWeekdays.Normalize(b.DailyWeekdays),
                b.DailyLastCompletedOn != null ? DateOnly.FromDateTime(b.DailyLastCompletedOn.Value) : null))];
    }

    private List<HabitItemStatsDto> BuildHabitItemStats(IReadOnlyList<BoardItemRef> items)
    {
        return [.. items
            .Where(b => b.Section == BoardSection.Habit)
            .Select(b => new HabitItemStatsDto(
                b.Id,
                b.Title,
                DateOnly.FromDateTime(timeZone.ConvertToLocal(b.CreatedAtUtc).DateTime),
                b.TargetCount,
                Enum.IsDefined((HabitResetPeriod)b.ResetPeriod) ? (HabitResetPeriod)b.ResetPeriod : HabitResetPeriod.Daily,
                HabitSchedule.Normalize(b.HabitWeekdays)))];
    }

    public async Task<ActivityDashboardDto> GetDashboardAsync(
        Guid userId,
        string? periodKey,
        string? tag,
        CancellationToken cancellationToken = default)
    {
        var userCache = cache.GetOrCreate(userId);
        var normalizedPeriod = NormalizePeriodKey(periodKey);
        if (TryGetCachedToday(userCache, out var cachedToday, out _)
            && userCache.Dashboard.TryGetValue((normalizedPeriod, tag, cachedToday), out var cached))
        {
            return cached;
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var (utcToday, dayStart) = await LoadAndCacheDayAsync(db, userCache, userId, cancellationToken);
        (string?, string?, DateOnly) cacheKey = (normalizedPeriod, tag, utcToday);
        if (userCache.Dashboard.TryGetValue(cacheKey, out var cachedAfterLoad))
        {
            return cachedAfterLoad;
        }

        var options = await BuildDailyPeriodOptionsAsync(db, userId, utcToday, dayStart, cancellationToken);
        (var key, var start, var end) = ActivityStatisticsCalculator.ResolveActivityPeriod(periodKey, utcToday, options);

        // One day of margin on each side keeps boundary events for any timezone offset.
        var fromUtc = start.AddDays(-1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var toUtc = end.AddDays(2).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        var (availableTags, allowedIds) = await LoadTagFilterAsync(userId, tag, cancellationToken);

        var rows = await EventsInRange(db, userId, fromUtc, toUtc, allowedIds)
            .Select(e => new UserActivityEventRecord(e.OccurredAtUtc, e.EventType, e.BoardItemId, e.DurationSeconds, e.CustomLabel))
            .ToListAsync(cancellationToken);

        var built = ActivityStatisticsCalculator.BuildDashboard(rows, key, start, end, utcToday, timeZone, dayStart);
        var result = built with { AvailableTags = availableTags };
        userCache.Dashboard.Set(cacheKey, result);
        return result;
    }

    public async Task<DailyContributionsViewDto> GetDailyContributionsAsync(
        Guid userId,
        string? periodKey,
        string? tag,
        CancellationToken cancellationToken = default)
    {
        var userCache = cache.GetOrCreate(userId);
        var normalizedPeriod = NormalizePeriodKey(periodKey);
        if (TryGetCachedToday(userCache, out var cachedToday, out _)
            && userCache.DailyContributions.TryGetValue((normalizedPeriod, tag, cachedToday), out var cached))
        {
            return cached;
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var (utcToday, dayStart) = await LoadAndCacheDayAsync(db, userCache, userId, cancellationToken);
        (string?, string?, DateOnly) cacheKey = (normalizedPeriod, tag, utcToday);
        if (userCache.DailyContributions.TryGetValue(cacheKey, out var cachedAfterLoad))
        {
            return cachedAfterLoad;
        }

        var ctx = await LoadContributionsQueryAsync(
            db,
            userId,
            new ContributionsQueryOptions(BoardSection.Daily, periodKey, tag, utcToday, dayStart),
            cancellationToken);

        List<DailyItemStatsDto> dailyItemRows = [.. ctx.ItemRows.Select(b => new DailyItemStatsDto(
            b.Id,
            b.Title,
            b.DailyStartDate != null ? DateOnly.FromDateTime(b.DailyStartDate.Value) : null,
            DateOnly.FromDateTime(timeZone.ConvertToLocal(b.CreatedAtUtc).DateTime),
            Enum.IsDefined((DailyRepeatType)b.DailyRepeatType) ? (DailyRepeatType)b.DailyRepeatType : DailyRepeatType.Daily,
            b.DailyRepeatInterval < 1 ? 1 : Math.Min(999, b.DailyRepeatInterval),
            DailyWeekdays.Normalize(b.DailyWeekdays),
            b.DailyLastCompletedOn != null ? DateOnly.FromDateTime(b.DailyLastCompletedOn.Value) : null
        ))];

        var result = ActivityStatisticsCalculator.BuildDailyContributions(
            ctx.EventRows,
            dailyItemRows,
            new ContributionsRangeContext(
                ctx.Key,
                ctx.Options,
                ctx.RangeStart,
                ctx.RangeEnd,
                ctx.UtcToday,
                timeZone,
                dayStart));

        userCache.DailyContributions.Set(cacheKey, result);
        return result;
    }

    public async Task<HabitContributionsViewDto> GetHabitContributionsAsync(
        Guid userId,
        string? periodKey,
        string? tag,
        CancellationToken cancellationToken = default)
    {
        var userCache = cache.GetOrCreate(userId);
        var normalizedPeriod = NormalizePeriodKey(periodKey);
        if (TryGetCachedToday(userCache, out var cachedToday, out _)
            && userCache.HabitContributions.TryGetValue((normalizedPeriod, tag, cachedToday), out var cached))
        {
            return cached;
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var (utcToday, dayStart) = await LoadAndCacheDayAsync(db, userCache, userId, cancellationToken);
        (string?, string?, DateOnly) cacheKey = (normalizedPeriod, tag, utcToday);
        if (userCache.HabitContributions.TryGetValue(cacheKey, out var cachedAfterLoad))
        {
            return cachedAfterLoad;
        }

        var ctx = await LoadContributionsQueryAsync(
            db,
            userId,
            new ContributionsQueryOptions(BoardSection.Habit, periodKey, tag, utcToday, dayStart),
            cancellationToken);

        var result = ActivityStatisticsCalculator.BuildHabitContributions(
            ctx.EventRows,
            [.. ctx.ItemRows.Select(b => new HabitItemStatsDto(
                b.Id,
                b.Title,
                DateOnly.FromDateTime(timeZone.ConvertToLocal(b.CreatedAtUtc).DateTime),
                b.TargetCount,
                Enum.IsDefined((HabitResetPeriod)b.ResetPeriod) ? (HabitResetPeriod)b.ResetPeriod : HabitResetPeriod.Daily,
                HabitSchedule.Normalize(b.HabitWeekdays)))],
            new ContributionsRangeContext(
                ctx.Key,
                ctx.Options,
                ctx.RangeStart,
                ctx.RangeEnd,
                ctx.UtcToday,
                timeZone,
                dayStart));

        userCache.HabitContributions.Set(cacheKey, result);
        return result;
    }

    private static IQueryable<UserActivityEventEntity> EventsInRange(
        ApplicationDbContext db,
        Guid userId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        HashSet<Guid>? allowedIds)
    {
        var ev = db.UserActivityEvents.AsNoTracking()
            .Where(e => e.UserId == userId && e.OccurredAtUtc >= fromUtc && e.OccurredAtUtc < toUtc);
        if (allowedIds is not null)
        {
            ev = ev.Where(e => e.BoardItemId != null && allowedIds.Contains(e.BoardItemId.Value));
        }

        return ev;
    }

    private async Task<ContributionsQueryContext> LoadContributionsQueryAsync(
        ApplicationDbContext db,
        Guid userId,
        ContributionsQueryOptions options,
        CancellationToken cancellationToken)
    {
        var periodOptions = await BuildDailyPeriodOptionsAsync(db, userId, options.UtcToday, options.DayStartLocalTime, cancellationToken);
        (var key, var rangeStart, var rangeEnd) =
            ActivityStatisticsCalculator.ResolveActivityPeriod(options.PeriodKey, options.UtcToday, periodOptions);

        // One day of margin on each side keeps boundary events for any timezone offset.
        var fromUtc = rangeStart.AddDays(-1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var toUtc = rangeEnd.AddDays(2).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        var allowedIds = await GetBoardItemIdsMatchingTagOrNullAsync(db, userId, options.Tag, cancellationToken);

        var itemQ = db.BoardItems.AsNoTracking()
            .Where(b => b.UserId == userId && b.DeletedAtUtc == null && b.Section == options.Section);
        if (allowedIds is not null)
        {
            itemQ = itemQ.Where(b => allowedIds.Contains(b.Id));
        }

        var itemRows = await itemQ
            .OrderBy(b => b.Title)
            .Select(b => new BoardItemRef(b.Id, b.Section, b.Title, b.DailyStartDate, b.CreatedAtUtc, b.DailyRepeatType, b.DailyRepeatInterval, b.DailyWeekdays, b.DailyLastCompletedOn, b.TargetCount, b.HabitWeekdays, b.ResetPeriod))
            .ToListAsync(cancellationToken);

        var eventRows = await EventsInRange(db, userId, fromUtc, toUtc, allowedIds)
            .Select(e => new UserActivityEventRecord(e.OccurredAtUtc, e.EventType, e.BoardItemId, e.DurationSeconds, e.CustomLabel))
            .ToListAsync(cancellationToken);

        return new ContributionsQueryContext(periodOptions, key, rangeStart, rangeEnd, options.UtcToday, eventRows, itemRows);
    }

    private sealed record BoardItemRef(
        Guid Id,
        BoardSection Section,
        string Title,
        DateTime? DailyStartDate,
        DateTimeOffset CreatedAtUtc,
        int DailyRepeatType,
        int DailyRepeatInterval,
        int DailyWeekdays,
        DateTime? DailyLastCompletedOn,
        int? TargetCount,
        int HabitWeekdays,
        int ResetPeriod);

    private sealed record ContributionsQueryOptions(
        BoardSection Section,
        string? PeriodKey,
        string? Tag,
        DateOnly UtcToday,
        TimeSpan? DayStartLocalTime);

    private sealed record ContributionsQueryContext(
        IReadOnlyList<DailyGraphPeriodOption> Options,
        string Key,
        DateOnly RangeStart,
        DateOnly RangeEnd,
        DateOnly UtcToday,
        List<UserActivityEventRecord> EventRows,
        List<BoardItemRef> ItemRows);

    private static async Task<IReadOnlyList<string>> GetDistinctTagsForUserAsync(
        ApplicationDbContext db,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var rawTags = await db.Database
            .SqlQuery<string>($"""
                SELECT DISTINCT btrim(t) AS "Value"
                FROM "BoardItems",
                LATERAL unnest(string_to_array("Tags", ',')) AS t
                WHERE "UserId" = {userId}
                  AND "DeletedAtUtc" IS NULL
                  AND "Tags" IS NOT NULL
                  AND "Tags" <> ''
                  AND btrim(t) <> ''
                """)
            .ToListAsync(cancellationToken);

        HashSet<string> set = new(rawTags, StringComparer.OrdinalIgnoreCase);
        return [.. set.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)];
    }

    private static async Task<HashSet<Guid>?> GetBoardItemIdsMatchingTagOrNullAsync(
        ApplicationDbContext db,
        Guid userId,
        string? tag,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return null;
        }

        var wantedTags = tag.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (wantedTags.Length == 0)
        {
            return null;
        }

        // Build one UNION query so a multi-tag filter costs one round trip instead
        // of one query per tag. Distinct collapses items that match several tags.
        IQueryable<Guid>? union = null;
        foreach (var wanted in wantedTags)
        {
            var branch = MatchingTagQuery(db, userId, wanted);
            union = union is null ? branch : union.Concat(branch);
        }

        if (union is null)
        {
            return [];
        }

        return [.. await union.Distinct().ToListAsync(cancellationToken)];
    }

    private static IQueryable<Guid> MatchingTagQuery(ApplicationDbContext db, Guid userId, string tag)
    {
        // Case-insensitive match on the CSV column, mirroring the OrdinalIgnoreCase
        // in-memory semantics. LIKE wildcards in the tag are escaped so they match
        // literally. Only the id column loads, never the full row.
        var escaped = EscapeLikePattern(tag);
        return db.BoardItems.AsNoTracking()
            .Where(b => b.UserId == userId && b.DeletedAtUtc == null
                && b.Tags != null
                && (EF.Functions.ILike(b.Tags, escaped)
                    || EF.Functions.ILike(b.Tags, escaped + ",%")
                    || EF.Functions.ILike(b.Tags, "%," + escaped + ",%")
                    || EF.Functions.ILike(b.Tags, "%," + escaped)))
            .Select(b => b.Id);
    }

    private static string EscapeLikePattern(string value) =>
        value.Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("%", @"\%", StringComparison.Ordinal)
            .Replace("_", @"\_", StringComparison.Ordinal);

    private async Task<IReadOnlyList<DailyGraphPeriodOption>> BuildDailyPeriodOptionsAsync(
        ApplicationDbContext db,
        Guid userId,
        DateOnly utcToday,
        TimeSpan? dayStartLocalTime,
        CancellationToken cancellationToken)
    {
        var firstOccurred = await db.UserActivityEvents.AsNoTracking()
            .Where(e => e.UserId == userId && e.EventType == ActivityEventType.DailyComplete)
            .OrderBy(e => e.OccurredAtUtc)
            .Select(e => (DateTimeOffset?)e.OccurredAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        var firstRows = firstOccurred is null
            ? []
            : new[]
            {
                new UserActivityEventRecord(
                    firstOccurred.Value,
                    ActivityEventType.DailyComplete,
                    null,
                    null,
                    null)
            };

        return ActivityStatisticsCalculator.BuildPeriodOptions(utcToday, firstRows, timeZone, dayStartLocalTime);
    }

    private static string? NormalizePeriodKey(string? periodKey) =>
        string.IsNullOrWhiteSpace(periodKey) || string.Equals(periodKey, DailyGraphPeriods.Rolling370Days, StringComparison.Ordinal)
            ? null
            : periodKey;

    public async Task<IReadOnlyList<ActivityDayEventDto>> GetActivityEventsAsync( // NOSONAR: public API with a fixed paging signature used by MCP and assistant tools. A record parameter would break those callers.
        Guid userId,
        DateOnly startDate,
        DateOnly endDate,
        ActivityEventType? eventType = null,
        Guid? boardItemId = null,
        int limit = 50,
        int offset = 0,
        CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(limit, 1, 200);
        var skip = Math.Max(0, offset);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var (_, dayStart) = await TodayAndDayStartAsync(db, userId, cancellationToken);

        // Query the exact UTC span that maps to the requested local days. This keeps
        // paging stable because the database orders and skips rows instead of the
        // client filtering a wider window in memory.
        var fromUtc = LocalDayStartUtc(startDate, dayStart);
        var toUtc = LocalDayStartUtc(endDate.AddDays(1), dayStart);

        var query = db.UserActivityEvents.AsNoTracking()
            .Where(e => e.UserId == userId && e.OccurredAtUtc >= fromUtc && e.OccurredAtUtc < toUtc);

        if (eventType.HasValue)
        {
            query = query.Where(e => e.EventType == eventType.Value);
        }

        if (boardItemId.HasValue)
        {
            query = query.Where(e => e.BoardItemId == boardItemId.Value);
        }

        var rows = await query
            .OrderByDescending(e => e.OccurredAtUtc)
            .ThenByDescending(e => e.Id)
            .Skip(skip)
            .Take(take)
            .Select(e => new UserActivityEventRecord(e.OccurredAtUtc, e.EventType, e.BoardItemId, e.DurationSeconds, e.CustomLabel))
            .ToListAsync(cancellationToken);

        List<Guid> boardIds = [.. rows.Select(x => x.BoardItemId).OfType<Guid>().Distinct()];
        IReadOnlyDictionary<Guid, string> titles = boardIds.Count == 0
            ? FrozenDictionary<Guid, string>.Empty
            : await db.BoardItems.AsNoTracking()
                .Where(b => b.UserId == userId && boardIds.Contains(b.Id))
                .ToDictionaryAsync(b => b.Id, b => b.Title, cancellationToken);

        return rows.Select(r => new ActivityDayEventDto(
            r.OccurredAtUtc,
            r.EventType,
            r.EventType.ToString(),
            r.BoardItemId.HasValue && titles.TryGetValue(r.BoardItemId.Value, out var title) ? title : null,
            r.DurationSeconds,
            r.CustomLabel)).ToList();
    }

    private DateTimeOffset LocalDayStartUtc(DateOnly day, TimeSpan? dayStartLocalTime)
    {
        var start = dayStartLocalTime is { } value && value > TimeSpan.Zero && value < TimeSpan.FromDays(1)
            ? value
            : TimeSpan.Zero;
        var localWallTime = new DateTimeOffset(
            day.ToDateTime(TimeOnly.MinValue).Add(start),
            TimeSpan.Zero);
        return timeZone.ConvertToUtc(localWallTime);
    }

    public async Task<TimerSummaryDto> GetTimerSummaryAsync(
        Guid userId,
        DateOnly day,
        CancellationToken cancellationToken = default)
    {
        var detail = await GetActivityDayDetailAsync(userId, day, null, cancellationToken);
        var timerEvents = detail.Events
            .Where(e => e.EventType == ActivityEventType.TimerSession)
            .ToList();

        var totalSeconds = timerEvents.Sum(e => e.DurationSeconds ?? 0);
        var sessions = timerEvents.Select(e => new TimerSessionBreakdownDto(
            null,
            e.BoardItemTitle,
            e.CustomLabel,
            e.DurationSeconds ?? 0,
            e.OccurredAtUtc)).ToList();

        return new TimerSummaryDto(
            day,
            totalSeconds,
            (int)Math.Round(totalSeconds / 60.0),
            sessions.Count,
            sessions);
    }
}

public sealed record TimerSessionBreakdownDto(
    Guid? BoardItemId,
    string? Title,
    string? CustomLabel,
    int DurationSeconds,
    DateTimeOffset OccurredAtUtc);

public sealed record TimerSummaryDto(
    DateOnly Date,
    int TotalSeconds,
    int TotalMinutes,
    int SessionCount,
    IReadOnlyList<TimerSessionBreakdownDto> Sessions);
