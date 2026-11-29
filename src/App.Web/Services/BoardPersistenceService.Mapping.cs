using System.Collections.Frozen;

using App.Shared.RCL;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Data;

using Microsoft.EntityFrameworkCore;

namespace App.Web.Services;

public sealed partial class BoardPersistenceService
{
    private static readonly IReadOnlyDictionary<Guid, int> EmptyDailyStreaks =
        FrozenDictionary<Guid, int>.Empty;

    /// <summary>
    ///     Maps the entity to its API model and queries the database for daily streaks. The streak
    ///     queries use <see cref="IDbContextFactory{ApplicationDbContext}"/> so they do not overlap
    ///     the scoped context. Await this before <see cref="IBoardChangeNotifier.NotifyBoardChangedAsync" />
    ///     to keep the notification after the streak read.
    /// </summary>
    private async Task<BoardItem> ToModelWithDailyStreaksAsync(
        Guid userId,
        BoardItemEntity entity,
        CancellationToken cancellationToken = default)
    {
        var (today, dayStart) = await TodayAndDayStartAsync(userId, cancellationToken);
        if (entity.Section != BoardSection.Daily)
        {
            return ToModelWithToday(entity, today, EmptyDailyStreaks);
        }

        await using var readDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var singleDailyList = new List<BoardItemEntity> { entity };
        var streaks = await streakCalculator.BuildDailyStreakMapAsync(userId, singleDailyList, today, dayStart, readDb, cancellationToken);
        return ToModelWithToday(entity, today, streaks);
    }

    private static BoardItem ToModelWithDailyStreaksAsync(
        BoardItemEntity entity,
        IReadOnlyDictionary<Guid, int> streaks,
        DateOnly today)
    {
        return ToModelWithToday(entity, today, streaks);
    }

    private static BoardItem ToModelForDailyCheck(BoardItemEntity entity, DateOnly today)
    {
        return ToModelWithToday(entity, today, EmptyDailyStreaks);
    }

    private static (DateOnly? start, DateOnly? todoDue) ResolveDates(BoardItemEntity entity)
    {
        if (entity.Section == BoardSection.Daily)
        {
            return (entity.DailyStartDate is { } d0 ? DateOnly.FromDateTime(d0) : null, null);
        }
        if (entity.Section == BoardSection.Todo)
        {
            return (null, entity.DailyStartDate is { } d1 ? DateOnly.FromDateTime(d1) : null);
        }
        return (null, null);
    }

    private static (DailyRepeatType repeat, int interval, int weekdays) ResolveSchedule(BoardItemEntity entity)
    {
        if (entity.Section != BoardSection.Daily)
        {
            return (DailyRepeatType.Daily, 1, 0);
        }

        var repeat = Enum.IsDefined((DailyRepeatType)entity.DailyRepeatType)
            ? (DailyRepeatType)entity.DailyRepeatType
            : DailyRepeatType.Daily;
        var interval = entity.DailyRepeatInterval < 1 ? 1 : Math.Min(999, entity.DailyRepeatInterval);
        return (repeat, interval, DailyWeekdays.Normalize(entity.DailyWeekdays));
    }

    private static HabitResetPeriod ResolveResetPeriod(BoardItemEntity entity)
    {
        return Enum.IsDefined((HabitResetPeriod)entity.ResetPeriod)
            ? (HabitResetPeriod)entity.ResetPeriod
            : HabitResetPeriod.Daily;
    }

    private static DateOnly? HabitAnchor(BoardItemEntity entity) =>
        entity.HabitPeriodStart is { } d ? DateOnly.FromDateTime(d) : null;

    private static DateTime ToUtcDate(DateOnly day) =>
        day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

    internal static BoardItem ToModelWithToday(
        BoardItemEntity entity,
        DateOnly today,
        IReadOnlyDictionary<Guid, int> dailyStreakById)
    {
        var (start, todoDue) = ResolveDates(entity);
        var (repeat, interval, weekdays) = ResolveSchedule(entity);
        DateOnly? lastCompleted = entity.DailyLastCompletedOn is { } lc
            ? DateOnly.FromDateTime(lc)
            : null;
        DateOnly? postponedUntil = entity.DailyPostponedUntil is { } pu
            ? DateOnly.FromDateTime(pu)
            : null;
        DateOnly? postponedFrom = entity.DailyPostponedFrom is { } pf
            ? DateOnly.FromDateTime(pf)
            : null;
        DateOnly? skippedOn = entity.DailySkippedOn is { } sk
            ? DateOnly.FromDateTime(sk)
            : null;

        int displayCounter;
        if (entity.Section == BoardSection.Daily)
        {
            displayCounter = dailyStreakById.TryGetValue(entity.Id, out var computedStreak)
                ? computedStreak
                : entity.Counter;
        }
        else
        {
            displayCounter = entity.Counter;
        }

        var raw = new BoardItem(
            entity.Id,
            entity.Title,
            entity.IsCompleted,
            displayCounter,
            entity.Notes,
            entity.Tags,
            entity.TrackPlus,
            entity.TrackMinus,
            entity.NegativeCounter,
            ResolveResetPeriod(entity),
            start,
            repeat,
            interval,
            entity.ChecklistJson,
            lastCompleted,
            todoDue,
            entity.UpdatedAtUtc,
            entity.CreatedAtUtc,
            entity.SortOrder,
            entity.IsArchived,
            HabitAnchor(entity),
            weekdays,
            postponedUntil,
            postponedFrom,
            entity.TargetCount,
            skippedOn);
        return BoardItemMapper.WithLocalDay(raw, entity.Section, today);
    }
}
