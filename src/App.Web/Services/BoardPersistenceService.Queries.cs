using App.Shared.RCL;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Data;

using Microsoft.EntityFrameworkCore;

namespace App.Web.Services;

public sealed partial class BoardPersistenceService
{
    public async Task<BoardSection?> GetItemSectionAsync(
        Guid userId,
        Guid itemId,
        CancellationToken cancellationToken = default)
    {
        await using var readDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await readDb.BoardItems.AsNoTracking()
            .Where(x => x.UserId == userId && x.Id == itemId && x.DeletedAtUtc == null)
            .Select(x => (BoardSection?)x.Section)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public const int SnapshotMaxLimit = 10000;

    public async Task<BoardItem?> GetItemAsync(Guid userId, Guid itemId, CancellationToken cancellationToken = default)
    {
        await using var readDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await readDb.BoardItems.AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.UserId == userId && x.Id == itemId && x.DeletedAtUtc == null && !x.IsArchived,
                cancellationToken);
        return entity is null ? null : await ToModelWithDailyStreaksAsync(userId, entity, cancellationToken);
    }

    public async Task<BoardSnapshot> GetSnapshotAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        return await GetSnapshotAsync(userId, null, cancellationToken);
    }

    /// <summary>
    /// Full board mirror. An explicit <paramref name="limit"/> caps rows for paged
    /// consumers and bypasses the per-user cache. A caller without a limit gets the
    /// cached full mirror.
    /// </summary>
    public async Task<BoardSnapshot> GetSnapshotAsync(Guid userId, int? limit, CancellationToken cancellationToken = default)
    {
        using var activity = AppTelemetry.Activity.StartActivity("board.snapshot");
        if (limit is null)
        {
            var (cachedEntry, hit) = await snapshotCache.GetOrCreateAsync(
                userId,
                cached =>
                {
                    timeZone.SetOverride(cached.TimeZoneOverrideId);
                    return cached.Today == DailySchedule.LocalToday(timeZone, cached.DayStartLocalTime);
                },
                async ct =>
                {
                    var (snapshot, today, dayStart, tzOverride, streakMap) =
                        await LoadSnapshotFromDbAsync(userId, limit: null, ct);
                    streakCache.Set(userId, new CachedStreakMap(streakMap, today, dayStart, tzOverride));
                    return new CachedBoardSnapshot(snapshot, today, dayStart, tzOverride);
                },
                cancellationToken);
            timeZone.SetOverride(cachedEntry.TimeZoneOverrideId);
            AppTelemetry.RecordSnapshotCache(hit);
            return cachedEntry.Snapshot;
        }

        AppTelemetry.RecordSnapshotCache(hit: false);
        var (uncachedSnapshot, _, _, _, _) = await LoadSnapshotFromDbAsync(userId, limit, cancellationToken);
        return uncachedSnapshot;
    }

    private async Task<(BoardSnapshot Snapshot, DateOnly Today, TimeSpan? DayStart, string? TzOverride, Dictionary<Guid, int> StreakMap)>
        LoadSnapshotFromDbAsync(Guid userId, int? limit, CancellationToken cancellationToken)
    {
        var (today, dayStart, tzOverride) = await TodayAndDayStartFullAsync(userId, cancellationToken);
        await using var readDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var query = OrderSnapshot(LiveBoardItems(readDb, userId).AsNoTracking());
        var (items, truncated) = await TakeSnapshotPageAsync(query, limit, cancellationToken);

        var dailies = items.Where(x => x.Section == BoardSection.Daily).ToList();
        var dailyStreaks = await streakCalculator.BuildDailyStreakMapAsync(userId, dailies, today, dayStart, readDb, cancellationToken);
        var snapshot = BuildSnapshot(items, today, dailyStreaks, truncated);
        var streakMap = new Dictionary<Guid, int>(dailyStreaks);
        AppTelemetry.RecordSnapshot(snapshot.Habits.Count + snapshot.Dailies.Count + snapshot.Todos.Count);
        return (snapshot, today, dayStart, tzOverride, streakMap);
    }

    public async Task<Dictionary<Guid, int>> GetDailyStreakMapAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var (cachedEntry, _) = await streakCache.GetOrCreateAsync(
            userId,
            cached =>
            {
                timeZone.SetOverride(cached.TimeZoneOverrideId);
                return cached.Today == DailySchedule.LocalToday(timeZone, cached.DayStartLocalTime);
            },
            async ct =>
            {
                var (today, dayStart, tzOverride) = await TodayAndDayStartFullAsync(userId, ct);
                await using var readDb = await dbContextFactory.CreateDbContextAsync(ct);
                var dailies = await LiveBoardItems(readDb, userId).AsNoTracking()
                    .Where(x => x.Section == BoardSection.Daily)
                    .ToListAsync(ct);
                var map = await streakCalculator.BuildDailyStreakMapAsync(userId, dailies, today, dayStart, readDb, ct);
                return new CachedStreakMap(new Dictionary<Guid, int>(map), today, dayStart, tzOverride);
            },
            cancellationToken);
        timeZone.SetOverride(cachedEntry.TimeZoneOverrideId);
        return cachedEntry.Streaks;
    }

    public async Task<BoardSnapshot> GetArchivedSnapshotAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        return await GetArchivedSnapshotAsync(userId, null, cancellationToken);
    }

    public async Task<BoardSnapshot> GetArchivedSnapshotAsync(Guid userId, int? limit, CancellationToken cancellationToken = default)
    {
        await using var readDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var query = OrderSnapshot(
            readDb.BoardItems.AsNoTracking()
                .Where(x => x.UserId == userId && x.DeletedAtUtc == null && x.IsArchived));
        var (items, truncated) = await TakeSnapshotPageAsync(query, limit, cancellationToken);
        var today = await TodayAsync(userId, cancellationToken);
        return BuildSnapshot(items, today, EmptyDailyStreaks, truncated);
    }

    private static IQueryable<BoardItemEntity> OrderSnapshot(IQueryable<BoardItemEntity> query) =>
        query.OrderBy(x => x.SortOrder)
            .ThenBy(x => x.CreatedAtUtc)
            .ThenBy(x => x.Id);

    private static async Task<(List<BoardItemEntity> Items, bool Truncated)> TakeSnapshotPageAsync(
        IQueryable<BoardItemEntity> query,
        int? limit,
        CancellationToken cancellationToken)
    {
        var take = limit is { } requested ? Math.Clamp(requested, 1, SnapshotMaxLimit) : SnapshotMaxLimit;
        var items = await query.Take(take + 1).ToListAsync(cancellationToken);
        var truncated = items.Count > take;
        if (truncated)
        {
            items.RemoveAt(items.Count - 1);
        }

        return (items, truncated);
    }

    private static BoardSnapshot BuildSnapshot(
        IEnumerable<BoardItemEntity> items,
        DateOnly today,
        IReadOnlyDictionary<Guid, int> dailyStreaks,
        bool truncated = false)
    {
        var dailies = items.Where(x => x.Section == BoardSection.Daily).ToList();
        return new BoardSnapshot(
            [.. BoardOrdering.SortHabits(
                items.Where(x => x.Section == BoardSection.Habit),
                x => x.SortOrder,
                x => x.CreatedAtUtc,
                x => x.Id)
                .Select(x => ToModelWithToday(x, today, dailyStreaks))
                .OfType<HabitItem>()],
            [.. BoardOrdering.SortDailies(
                dailies,
                x => IsDailyEntityCompleteForToday(x, today),
                x => x.SortOrder,
                x => x.CreatedAtUtc,
                x => x.Id)
                .Select(x => ToModelWithToday(x, today, dailyStreaks))
                .OfType<DailyItem>()],
            [.. BoardOrdering.SortTodos(
                items.Where(x => x.Section == BoardSection.Todo)
                    .Select(x => ToModelWithToday(x, today, dailyStreaks))
                    .OfType<TodoItem>(),
                x => x.IsCompleted,
                x => x.TodoDueDate,
                x => x.SortOrder ?? double.MaxValue,
                x => x.CreatedAtUtc ?? DateTimeOffset.MaxValue,
                x => x.Id)],
            Truncated: truncated);
    }

    public Task<IReadOnlyList<BoardItem>> SearchItemsAsync(
        Guid userId,
        string? query,
        string? tag,
        BoardSection? section,
        int limit,
        CancellationToken cancellationToken = default)
        => SearchItemsAsync(userId, query, tag, section, limit, false, cancellationToken);

    public async Task<IReadOnlyList<BoardItem>> SearchItemsAsync(
        Guid userId,
        string? query,
        string? tag,
        BoardSection? section,
        int limit,
        bool includeArchived,
        CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(limit, 1, 200);
        await using var readDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var baseQuery = includeArchived
            ? readDb.BoardItems.Where(x => x.UserId == userId && x.DeletedAtUtc == null)
            : LiveBoardItems(readDb, userId);
        var filtered = baseQuery.AsNoTracking();
        if (section.HasValue)
        {
            filtered = filtered.Where(x => x.Section == section.Value);
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            var pattern = "%" + EscapeLikePattern(query.Trim()) + "%";
            filtered = filtered.Where(x =>
                EF.Functions.ILike(x.Title, pattern) ||
                (x.Notes != null && EF.Functions.ILike(x.Notes, pattern)) ||
                (x.Tags != null && EF.Functions.ILike(x.Tags, pattern)));
        }

        if (!string.IsNullOrWhiteSpace(tag))
        {
            // Match the tag as a whole token, not a substring. Doing this before
            // Take keeps an exact match from being pushed out by unrelated tags
            // that contain the same letters.
            var wanted = EscapeLikePattern(tag.Trim());
            var exact = wanted;
            var prefix = wanted + ",%";
            var prefixSpaced = wanted + ", %";
            var middle = "%," + wanted + ",%";
            var middleSpaced = "%, " + wanted + ",%";
            var suffix = "%," + wanted;
            var suffixSpaced = "%, " + wanted;
            filtered = filtered.Where(x => x.Tags != null && (
                EF.Functions.ILike(x.Tags, exact) ||
                EF.Functions.ILike(x.Tags, prefix) ||
                EF.Functions.ILike(x.Tags, prefixSpaced) ||
                EF.Functions.ILike(x.Tags, middle) ||
                EF.Functions.ILike(x.Tags, middleSpaced) ||
                EF.Functions.ILike(x.Tags, suffix) ||
                EF.Functions.ILike(x.Tags, suffixSpaced)));
        }

        var entities = await filtered
            .OrderBy(x => x.SortOrder)
            .ThenBy(x => x.CreatedAtUtc)
            .ThenBy(x => x.Id)
            .Take(take)
            .ToListAsync(cancellationToken);

        var (today, dayStart) = await UserDayContext.LoadAsync(readDb, userId, timeZone, cancellationToken);
        var dailies = entities.Where(x => x.Section == BoardSection.Daily).ToList();
        var streaks = dailies.Count == 0
            ? EmptyDailyStreaks
            : await streakCalculator.BuildDailyStreakMapAsync(userId, dailies, today, dayStart, readDb, cancellationToken);
        return entities.Select(e => ToModelWithToday(e, today, streaks)).ToList();
    }

    /// <summary>
    /// Finds active items whose title closely matches <paramref name="title"/>.
    /// Used to warn before creating duplicates.
    /// Numbered series such as "Batch 1" and "Batch 2" never match.
    /// </summary>
    public async Task<IReadOnlyList<(Guid Id, string Title)>> FindSimilarActiveTitlesAsync(
        Guid userId,
        BoardSection section,
        string title,
        int limit = 3,
        CancellationToken cancellationToken = default)
    {
        var wanted = App.Shared.RCL.Services.BoardTitleSimilarity.Normalize(title);
        if (wanted.Length == 0)
        {
            return [];
        }

        await using var readDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var matches = new List<(Guid Id, string Title, int Rank)>();
        var lastId = Guid.Empty;
        const int pageSize = 1_000;
        while (true)
        {
            // Page by id so a large board never loads every title into memory at once.
            var page = await LiveBoardItems(readDb, userId).AsNoTracking()
                .Where(x => x.Section == section && x.Id.CompareTo(lastId) > 0)
                .OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.Title })
                .Take(pageSize)
                .ToListAsync(cancellationToken);

            foreach (var candidate in page)
            {
                var normalized = App.Shared.RCL.Services.BoardTitleSimilarity.Normalize(candidate.Title);
                if (normalized.Length == 0)
                {
                    continue;
                }

                if (string.Equals(normalized, wanted, StringComparison.Ordinal))
                {
                    matches.Add((candidate.Id, candidate.Title, 0));
                }
                else if (App.Shared.RCL.Services.BoardTitleSimilarity.IsSimilar(candidate.Title, title))
                {
                    matches.Add((candidate.Id, candidate.Title, 1));
                }
            }

            if (page.Count < pageSize)
            {
                break;
            }

            lastId = page[^1].Id;
        }

        return [.. matches
            .OrderBy(m => m.Rank)
            .ThenBy(m => m.Title, StringComparer.Ordinal)
            .Take(Math.Clamp(limit, 1, 10))
            .Select(m => (m.Id, m.Title))];
    }
}
