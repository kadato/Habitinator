using WeekdayMask = App.Shared.RCL.Models.DailyWeekdays;

namespace App.Shared.RCL.Models;

/// <summary>
///     The flat set of stored board fields. Server rows, SQLite rows, the local mirror, and the
///     data export all project through this class, so a field added to the board is added in one
///     place instead of four hand-written mappers.
/// </summary>
public class BoardItemFields
{
    public Guid Id { get; set; }

    public BoardSection Section { get; set; }

    public string Title { get; set; } = "";

    public string? Notes { get; set; }

    public string? Tags { get; set; }

    public string? ChecklistJson { get; set; }

    public bool IsArchived { get; set; }

    public double? SortOrder { get; set; }

    public DateTimeOffset? ServerUpdatedAtUtc { get; set; }

    public DateTimeOffset? CreatedAtUtc { get; set; }

    public bool IsCompleted { get; set; }

    public int Counter { get; set; }

    public int NegativeCounter { get; set; }

    public bool TrackPlus { get; set; } = true;

    public bool TrackMinus { get; set; } = true;

    public HabitResetPeriod ResetPeriod { get; set; } = HabitResetPeriod.Daily;

    public DateOnly? HabitPeriodStart { get; set; }

    public int? TargetCount { get; set; }

    public int HabitWeekdays { get; set; }

    public DateOnly? DailyStartDate { get; set; }

    public DailyRepeatType DailyRepeat { get; set; } = DailyRepeatType.Daily;

    public int DailyRepeatInterval { get; set; } = 1;

    public int DailyWeekdays { get; set; }

    public DateOnly? DailyLastCompletedOn { get; set; }

    public DateOnly? DailyPostponedUntil { get; set; }

    public DateOnly? DailyPostponedFrom { get; set; }

    public DateOnly? DailySkippedOn { get; set; }

    public DateOnly? TodoDueDate { get; set; }

    /// <summary>Copies every stored field from another projection.</summary>
    public void CopyFrom(BoardItemFields source)
    {
        ArgumentNullException.ThrowIfNull(source);

        Id = source.Id;
        Section = source.Section;
        Title = source.Title;
        Notes = source.Notes;
        Tags = source.Tags;
        ChecklistJson = source.ChecklistJson;
        IsArchived = source.IsArchived;
        SortOrder = source.SortOrder;
        ServerUpdatedAtUtc = source.ServerUpdatedAtUtc;
        CreatedAtUtc = source.CreatedAtUtc;
        IsCompleted = source.IsCompleted;
        Counter = source.Counter;
        NegativeCounter = source.NegativeCounter;
        TrackPlus = source.TrackPlus;
        TrackMinus = source.TrackMinus;
        ResetPeriod = source.ResetPeriod;
        HabitPeriodStart = source.HabitPeriodStart;
        TargetCount = source.TargetCount;
        HabitWeekdays = source.HabitWeekdays;
        DailyStartDate = source.DailyStartDate;
        DailyRepeat = source.DailyRepeat;
        DailyRepeatInterval = source.DailyRepeatInterval;
        DailyWeekdays = source.DailyWeekdays;
        DailyLastCompletedOn = source.DailyLastCompletedOn;
        DailyPostponedUntil = source.DailyPostponedUntil;
        DailyPostponedFrom = source.DailyPostponedFrom;
        DailySkippedOn = source.DailySkippedOn;
        TodoDueDate = source.TodoDueDate;
    }

    /// <summary>Copies every stored field from a section item.</summary>
    public void CopyFrom(BoardItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        Id = item.Id;
        Section = item.Section;
        Title = item.Title;
        Notes = item.Notes;
        Tags = item.Tags;
        ChecklistJson = item.ChecklistJson;
        IsArchived = item.IsArchived;
        SortOrder = item.SortOrder;
        ServerUpdatedAtUtc = item.ServerUpdatedAtUtc;
        CreatedAtUtc = item.CreatedAtUtc;

        switch (item)
        {
            case HabitItem habit:
                Counter = habit.Counter;
                NegativeCounter = habit.NegativeCounter;
                TrackPlus = habit.TrackPlus;
                TrackMinus = habit.TrackMinus;
                ResetPeriod = habit.ResetPeriod;
                HabitPeriodStart = habit.HabitPeriodStart;
                TargetCount = habit.TargetCount;
                HabitWeekdays = habit.HabitWeekdays;
                break;
            case DailyItem daily:
                IsCompleted = daily.IsCompleted;
                Counter = daily.Counter;
                DailyStartDate = daily.DailyStartDate;
                DailyRepeat = daily.DailyRepeat;
                DailyRepeatInterval = daily.DailyRepeatInterval;
                DailyWeekdays = daily.DailyWeekdays;
                DailyLastCompletedOn = daily.DailyLastCompletedOn;
                DailyPostponedUntil = daily.DailyPostponedUntil;
                DailyPostponedFrom = daily.DailyPostponedFrom;
                DailySkippedOn = daily.DailySkippedOn;
                break;
            case TodoItem todo:
                IsCompleted = todo.IsCompleted;
                TodoDueDate = todo.TodoDueDate;
                break;
            default:
                throw new InvalidOperationException($"Unknown board item type {item.GetType().Name}.");
        }
    }

    /// <summary>
    ///     Builds the section item for <see cref="Section" />. Stored values that predate a rule
    ///     are normalized here, so every storage path produces the same item.
    /// </summary>
    public BoardItem ToModel() => Section switch
    {
        BoardSection.Habit => new HabitItem
        {
            Id = Id,
            Title = Title,
            Notes = Notes,
            Tags = Tags,
            ChecklistJson = ChecklistJson,
            IsArchived = IsArchived,
            SortOrder = SortOrder,
            ServerUpdatedAtUtc = ServerUpdatedAtUtc,
            CreatedAtUtc = CreatedAtUtc,
            Counter = Counter,
            NegativeCounter = NegativeCounter,
            TrackPlus = TrackPlus,
            TrackMinus = TrackMinus,
            ResetPeriod = Enum.IsDefined(ResetPeriod) ? ResetPeriod : HabitResetPeriod.Daily,
            HabitPeriodStart = HabitPeriodStart,
            TargetCount = TargetCount,
            HabitWeekdays = HabitSchedule.Normalize(HabitWeekdays)
        },
        BoardSection.Daily => new DailyItem
        {
            Id = Id,
            Title = Title,
            Notes = Notes,
            Tags = Tags,
            ChecklistJson = ChecklistJson,
            IsArchived = IsArchived,
            SortOrder = SortOrder,
            ServerUpdatedAtUtc = ServerUpdatedAtUtc,
            CreatedAtUtc = CreatedAtUtc,
            IsCompleted = IsCompleted,
            Counter = Counter,
            DailyStartDate = DailyStartDate,
            DailyRepeat = Enum.IsDefined(DailyRepeat) ? DailyRepeat : DailyRepeatType.Daily,
            DailyRepeatInterval = Math.Clamp(DailyRepeatInterval, 1, 999),
            DailyWeekdays = WeekdayMask.Normalize(DailyWeekdays),
            DailyLastCompletedOn = DailyLastCompletedOn,
            DailyPostponedUntil = DailyPostponedUntil,
            DailyPostponedFrom = DailyPostponedFrom,
            DailySkippedOn = DailySkippedOn
        },
        BoardSection.Todo => new TodoItem
        {
            Id = Id,
            Title = Title,
            Notes = Notes,
            Tags = Tags,
            ChecklistJson = ChecklistJson,
            IsArchived = IsArchived,
            SortOrder = SortOrder,
            ServerUpdatedAtUtc = ServerUpdatedAtUtc,
            CreatedAtUtc = CreatedAtUtc,
            IsCompleted = IsCompleted,
            TodoDueDate = TodoDueDate
        },
        _ => throw new InvalidOperationException($"Unknown board section {Section}.")
    };

    /// <summary>Returns a copy of every stored field.</summary>
    public virtual BoardItemFields Clone()
    {
        var copy = new BoardItemFields();
        copy.CopyFrom(this);
        return copy;
    }
}
