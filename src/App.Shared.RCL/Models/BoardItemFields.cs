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

    public string? Cue { get; set; }

    public string? MinimumVersion { get; set; }

    public BoardPriority Priority { get; set; }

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

    public bool IsHardDeadline { get; set; }

    public TodoRepeatType TodoRepeat { get; set; }

    public int TodoRepeatInterval { get; set; } = 1;

    public int? TodoRepeatAnchorDay { get; set; }

    public DateOnly? TodoRepeatEndDate { get; set; }

    public DateOnly? TodoLastCompletedOn { get; set; }

    /// <summary>Copies every stored field from another projection.</summary>
    public void CopyFrom(BoardItemFields source)
    {
        ArgumentNullException.ThrowIfNull(source);

        Id = source.Id;
        Section = source.Section;
        Title = source.Title;
        Notes = source.Notes;
        Tags = source.Tags;
        Cue = source.Cue;
        MinimumVersion = source.MinimumVersion;
        Priority = source.Priority;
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
        IsHardDeadline = source.IsHardDeadline;
        TodoRepeat = source.TodoRepeat;
        TodoRepeatInterval = source.TodoRepeatInterval;
        TodoRepeatAnchorDay = source.TodoRepeatAnchorDay;
        TodoRepeatEndDate = source.TodoRepeatEndDate;
        TodoLastCompletedOn = source.TodoLastCompletedOn;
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
        Cue = item.Cue;
        MinimumVersion = item.MinimumVersion;
        Priority = item.Priority;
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
                IsHardDeadline = todo.IsHardDeadline;
                TodoRepeat = todo.TodoRepeat;
                TodoRepeatInterval = todo.TodoRepeatInterval;
                TodoRepeatAnchorDay = todo.TodoRepeatAnchorDay;
                TodoRepeatEndDate = todo.TodoRepeatEndDate;
                TodoLastCompletedOn = todo.TodoLastCompletedOn;
                break;
            default:
                throw new InvalidOperationException($"Unknown board item type {item.GetType().Name}.");
        }
    }

    /// <summary>
    ///     Resets the section-specific fields for a move to <paramref name="section" />. The
    ///     shared fields (title, notes, tags, priority, checklist, archive state, sort order) stay;
    ///     completion, counters, schedules, and dates start fresh for the target section.
    /// </summary>
    public void ChangeSection(BoardSection section, DateOnly today)
    {
        Section = section;
        IsCompleted = false;
        Counter = 0;
        NegativeCounter = 0;
        TrackPlus = true;
        TrackMinus = true;
        ResetPeriod = HabitResetPeriod.Daily;
        HabitPeriodStart = section == BoardSection.Habit ? today : null;
        TargetCount = null;
        HabitWeekdays = 0;
        DailyStartDate = null;
        DailyRepeat = DailyRepeatType.Daily;
        DailyRepeatInterval = 1;
        DailyWeekdays = 0;
        DailyLastCompletedOn = null;
        DailyPostponedUntil = null;
        DailyPostponedFrom = null;
        DailySkippedOn = null;
        TodoDueDate = null;
        IsHardDeadline = false;
        TodoRepeat = TodoRepeatType.None;
        TodoRepeatInterval = 1;
        TodoRepeatAnchorDay = null;
        TodoRepeatEndDate = null;
        TodoLastCompletedOn = null;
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
            Cue = Cue,
            MinimumVersion = MinimumVersion,
            Priority = BoardPriorityRules.Normalize(Priority),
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
            Cue = Cue,
            MinimumVersion = MinimumVersion,
            Priority = BoardPriorityRules.Normalize(Priority),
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
        BoardSection.Todo => ToTodoModel(),
        _ => throw new InvalidOperationException($"Unknown board section {Section}.")
    };

    private TodoItem ToTodoModel()
    {
        var repeat = TodoRepeatSchedule.EffectiveRepeat(TodoRepeat, TodoDueDate);
        return new TodoItem
        {
            Id = Id,
            Title = Title,
            Notes = Notes,
            Tags = Tags,
            Cue = Cue,
            MinimumVersion = MinimumVersion,
            Priority = BoardPriorityRules.Normalize(Priority),
            ChecklistJson = ChecklistJson,
            IsArchived = IsArchived,
            SortOrder = SortOrder,
            ServerUpdatedAtUtc = ServerUpdatedAtUtc,
            CreatedAtUtc = CreatedAtUtc,
            IsCompleted = IsCompleted,
            TodoDueDate = TodoDueDate,
            IsHardDeadline = IsHardDeadline,
            TodoRepeat = repeat,
            TodoRepeatInterval = TodoRepeatSchedule.NormalizeInterval(TodoRepeatInterval),
            TodoRepeatAnchorDay = repeat == TodoRepeatType.None
                ? null
                : TodoRepeatSchedule.NormalizeAnchorDay(TodoRepeatAnchorDay),
            TodoRepeatEndDate = repeat == TodoRepeatType.None ? null : TodoRepeatEndDate,
            TodoLastCompletedOn = TodoLastCompletedOn
        };
    }

    /// <summary>Returns a copy of every stored field.</summary>
    public virtual BoardItemFields Clone()
    {
        var copy = new BoardItemFields();
        copy.CopyFrom(this);
        return copy;
    }
}
