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
    ///     queries use <see cref="IDbContextFactory{ApplicationDbContext}" /> so they do not overlap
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

    private static DailyItem ToModelForDailyCheck(BoardItemEntity entity, DateOnly today)
    {
        return ToModelWithToday(entity, today, EmptyDailyStreaks) as DailyItem
               ?? throw new InvalidOperationException($"Board entity {entity.Id} is not a daily.");
    }

    private static BoardItem ToModelWithDailyStreaksAsync(
        BoardItemEntity entity,
        IReadOnlyDictionary<Guid, int> streaks,
        DateOnly today)
    {
        return ToModelWithToday(entity, today, streaks);
    }

    /// <summary>Projects a stored entity for the personal data export, without a streak lookup.</summary>
    internal static BoardItem ToStoredModel(BoardItemEntity entity, DateOnly today) =>
        ToModelWithToday(entity, today, EmptyDailyStreaks);

    /// <summary>
    ///     Reads the flat stored fields from the entity. Stored dates are UTC midnights of the local
    ///     calendar date the client wrote, so truncating the UTC day inverts the write convention.
    ///     Do not convert through the timezone here: for users west of UTC that shifts dates back a day.
    /// </summary>
    private static BoardItemFields ToFields(BoardItemEntity entity, int counter)
    {
        var (start, todoDue) = ResolveDates(entity);
        var (repeat, interval, weekdays) = ResolveSchedule(entity);
        return new BoardItemFields
        {
            Id = entity.Id,
            Section = entity.Section,
            Title = entity.Title,
            Notes = entity.Notes,
            Tags = entity.Tags,
            Priority = BoardPriorityRules.Normalize(entity.Priority),
            ChecklistJson = entity.ChecklistJson,
            IsArchived = entity.IsArchived,
            SortOrder = entity.SortOrder,
            ServerUpdatedAtUtc = entity.UpdatedAtUtc,
            CreatedAtUtc = entity.CreatedAtUtc,
            IsCompleted = entity.IsCompleted,
            Counter = counter,
            NegativeCounter = entity.NegativeCounter,
            TrackPlus = entity.TrackPlus,
            TrackMinus = entity.TrackMinus,
            ResetPeriod = ResolveResetPeriod(entity),
            HabitPeriodStart = HabitAnchor(entity),
            TargetCount = entity.TargetCount,
            HabitWeekdays = entity.HabitWeekdays,
            DailyStartDate = start,
            DailyRepeat = repeat,
            DailyRepeatInterval = interval,
            DailyWeekdays = weekdays,
            DailyLastCompletedOn = ToDateOnly(entity.DailyLastCompletedOn),
            DailyPostponedUntil = ToDateOnly(entity.DailyPostponedUntil),
            DailyPostponedFrom = ToDateOnly(entity.DailyPostponedFrom),
            DailySkippedOn = ToDateOnly(entity.DailySkippedOn),
            TodoDueDate = todoDue,
            TodoRepeat = entity.Section == BoardSection.Todo ? ResolveTodoRepeat(entity) : TodoRepeatType.None,
            TodoRepeatInterval = entity.Section == BoardSection.Todo
                ? TodoRepeatSchedule.NormalizeInterval(entity.TodoRepeatInterval)
                : 1,
            TodoRepeatAnchorDay = entity.Section == BoardSection.Todo
                ? TodoRepeatSchedule.NormalizeAnchorDay(entity.TodoRepeatAnchorDay)
                : null,
            TodoRepeatEndDate = entity.Section == BoardSection.Todo ? ToDateOnly(entity.TodoRepeatEndDate) : null,
            TodoLastCompletedOn = entity.Section == BoardSection.Todo ? ToDateOnly(entity.TodoLastCompletedOn) : null
        };
    }

    private static (DateOnly? start, DateOnly? todoDue) ResolveDates(BoardItemEntity entity)
    {
        if (entity.Section == BoardSection.Daily)
        {
            return (ToDateOnly(entity.DailyStartDate), null);
        }
        if (entity.Section == BoardSection.Todo)
        {
            return (null, ToDateOnly(entity.DailyStartDate));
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

    private static TodoRepeatType ResolveTodoRepeat(BoardItemEntity entity) =>
        Enum.IsDefined((TodoRepeatType)entity.TodoRepeat)
            ? (TodoRepeatType)entity.TodoRepeat
            : TodoRepeatType.None;

    private static HabitResetPeriod ResolveResetPeriod(BoardItemEntity entity)
    {
        return Enum.IsDefined((HabitResetPeriod)entity.ResetPeriod)
            ? (HabitResetPeriod)entity.ResetPeriod
            : HabitResetPeriod.Daily;
    }

    private static DateOnly? HabitAnchor(BoardItemEntity entity) => ToDateOnly(entity.HabitPeriodStart);

    private static DateOnly? ToDateOnly(DateTime? value) =>
        value is { } date ? DateOnly.FromDateTime(date) : null;

    private static DateTime ToUtcDate(DateOnly day) =>
        day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

    internal static BoardItem ToModelWithToday(
        BoardItemEntity entity,
        DateOnly today,
        IReadOnlyDictionary<Guid, int> dailyStreakById)
    {
        var displayCounter = entity.Section == BoardSection.Daily
            && dailyStreakById.TryGetValue(entity.Id, out var computedStreak)
                ? computedStreak
                : entity.Counter;
        return BoardItemMapper.WithLocalDay(ToFields(entity, displayCounter).ToModel(), today);
    }
}
