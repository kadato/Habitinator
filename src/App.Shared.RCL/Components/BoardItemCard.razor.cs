using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace App.Shared.RCL.Components;

public partial class BoardItemCard
{
    [Inject] public required IUserDayService UserDay { get; set; }
    [Inject] public required IUserDateFormatService DateFormatService { get; set; }

    [Parameter][EditorRequired] public required BoardItem Item { get; set; }
    [Parameter][EditorRequired] public BoardSection Section { get; set; }
    [Parameter] public bool CanReorder { get; set; }

    /// <summary>Current board search text. Matches are highlighted in the title, notes, and tags.</summary>
    [Parameter] public string? SearchQuery { get; set; }

    [Parameter] public EventCallback<BoardItemAction> OnAction { get; set; }
    [Parameter] public EventCallback<(Guid ChecklistItemId, bool IsDone)> OnSetChecklistItemDone { get; set; }

    /// <summary>Selection mode replaces the card actions with a checkbox and a tap toggles the row.</summary>
    [Parameter] public bool SelectionMode { get; set; }

    /// <summary>True while this row is part of the current bulk selection.</summary>
    [Parameter] public bool IsSelected { get; set; }

    /// <summary>True when the focus timer is running on this item.</summary>
    [Parameter] public bool IsFocusTarget { get; set; }

    /// <summary>True while a habit log or toggle is saving. Shows the pending state. Blocks double-tap.</summary>
    [Parameter] public bool IsBusy { get; set; }

    /// <summary>Saved locally and waiting for the outbox to drain.</summary>
    [Parameter] public bool IsPending { get; set; }

    /// <summary>Oldest missed scheduled day. Set for dailies with past misses in the catch-up window.</summary>
    [Parameter] public DateOnly? OverdueSince { get; set; }

    /// <summary>Current board day from the column, including the configured day-start rollback.</summary>
    [Parameter] public DateOnly? Today { get; set; }

    private bool _subtasksExpanded = true;
    private bool _tagsExpanded;
    private bool _menuLoaded;
    private BoardItem? _parsedForItem;
    private IReadOnlyList<DailyChecklistItem> _checklist = [];
    private List<string> _tagsList = [];

    protected override void OnParametersSet()
    {
        if (ReferenceEquals(_parsedForItem, Item))
        {
            return;
        }

        _parsedForItem = Item;
        _checklist = DailyChecklistJson.Parse(Item.ChecklistJson);
        _tagsList = [.. BoardTagUtil.ParseTags(Item.Tags)];
    }

    private IReadOnlyList<DailyChecklistItem> Checklist => _checklist;
    private int SubDone => Checklist.Count(x => x.IsDone);
    private int SubTotal => Checklist.Count;
    private List<string> TagsList => _tagsList;
    private bool HasBodyExtra => !string.IsNullOrWhiteSpace(Item.Notes) || SubTotal > 0 || TagsList.Count > 0;

    private string CardClass => $"board-card {RowClass}{(IsFocusTarget ? " board-card--focus-target" : string.Empty)}{(SelectionMode ? " board-card--selection" : string.Empty)}{(IsSelected ? " board-card--selected" : string.Empty)}";
    private string PriorityBadgeClass => $"board-priority board-priority--{Item.Priority.ToString().ToLowerInvariant()}";
    private string PriorityTitle => Loc.Board["{0} priority", BoardPriorityRules.Label(Item.Priority)]; private string SelectBoxClass => $"board-check board-check--select{(IsSelected ? " board-check--selected" : string.Empty)}";
    private string RowClass => GetRowClass(Item);
    private string CheckClass => GetCheckClass(Item);
    private static string AriaBool(bool condition) => condition ? "true" : "false";
    private BoardItem? _lastRenderedItem;
    private BoardSection? _lastRenderedSection;
    private bool? _lastRenderedCanReorder;
    private bool? _lastRenderedSubtasksExpanded;
    private bool? _lastRenderedTagsExpanded;
    private DateOnly? _lastRenderedOverdueSince;
    private DateOnly? _lastRenderedToday;
    private string? _lastRenderedSearchQuery;
    private bool? _lastRenderedIsFocusTarget;

    protected override bool ShouldRender()
    {
        return !Equals(_lastRenderedItem, Item)
               || _lastRenderedSection != Section
               || _lastRenderedCanReorder != CanReorder
               || _lastRenderedSubtasksExpanded != _subtasksExpanded
               || _lastRenderedTagsExpanded != _tagsExpanded
               || _lastRenderedOverdueSince != OverdueSince
               || _lastRenderedToday != Today
               || !string.Equals(_lastRenderedSearchQuery, SearchQuery, StringComparison.Ordinal)
               || _lastRenderedIsFocusTarget != IsFocusTarget
               || _lastRenderedSelectionMode != SelectionMode
               || _lastRenderedIsSelected != IsSelected
               || _lastRenderedIsBusy != IsBusy
               || _lastRenderedIsPending != IsPending
               || _lastRenderedMenuLoaded != _menuLoaded;
    }

    private bool? _lastRenderedIsBusy;
    private bool? _lastRenderedIsPending;
    private bool? _lastRenderedSelectionMode;
    private bool? _lastRenderedIsSelected;
    private bool? _lastRenderedMenuLoaded;

    protected override void OnAfterRender(bool firstRender)
    {
        _lastRenderedItem = Item;
        _lastRenderedSection = Section;
        _lastRenderedCanReorder = CanReorder;
        _lastRenderedSubtasksExpanded = _subtasksExpanded;
        _lastRenderedTagsExpanded = _tagsExpanded;
        _lastRenderedOverdueSince = OverdueSince;
        _lastRenderedToday = Today;
        _lastRenderedSearchQuery = SearchQuery;
        _lastRenderedIsFocusTarget = IsFocusTarget;
        _lastRenderedSelectionMode = SelectionMode;
        _lastRenderedIsSelected = IsSelected;
        _lastRenderedIsBusy = IsBusy;
        _lastRenderedIsPending = IsPending;
        _lastRenderedMenuLoaded = _menuLoaded;
    }

    private Task OpenCardMenuAsync(MudBlazor.MenuContext menu, MouseEventArgs e)
    {
        _menuLoaded = true;
        return menu.ToggleAsync(e);
    }

    private void OnMenuOpenChanged(bool open)
    {
        if (open)
        {
            _menuLoaded = true;
        }
    }

    private MarkupString Highlight(string? text) => new(SearchHighlight.ToHtml(text, SearchQuery));

    private void ToggleSubtasksExpand()
    {
        _subtasksExpanded = !_subtasksExpanded;
    }

    private void ToggleTagsExpand()
    {
        _tagsExpanded = !_tagsExpanded;
    }

    private static string GetRowClass(BoardItem item)
    {
        return item.Section switch
        {
            BoardSection.Habit => "board-row--habit",
            BoardSection.Daily => item is DailyItem { IsCompleted: true } ? "board-row--done" : "board-row--daily-open",
            BoardSection.Todo => item is TodoItem { IsCompleted: true } ? "board-row--done" : "board-row--todo-open",
            _ => string.Empty
        };
    }

    /// <summary>
    ///     Deterministic accent color per tag so the same tag always gets the same hue. The lightness is
    ///     theme-aware: darker in light mode, brighter in dark mode, so the text stays readable on both.
    /// </summary>
    private static string TagBadgeStyle(string tag)
    {
        var hue = StableHash(tag) % 360;
        return $"--tag-color: light-dark(hsl({hue} 65% 24%), hsl({hue} 75% 72%))";
    }

    private static int StableHash(string value)
    {
        unchecked
        {
            var hash = 17;
            foreach (var c in value)
            {
                hash = hash * 31 + c;
            }

            return hash;
        }
    }

    private static string GetCheckClass(BoardItem item)
    {
        if (item is DailyItem { IsCompleted: true } or TodoItem { IsCompleted: true })
        {
            return "board-check--ok";
        }

        return item.Section == BoardSection.Daily ? "board-check--daily" : "board-check--todo";
    }

    private string TodoDueCssClass(DateOnly due)
    {
        var days = due.DayNumber - BoardToday().DayNumber;
        return days switch
        {
            < 0 => "board-todo-due board-todo-due--overdue",
            0 => "board-todo-due board-todo-due--today",
            _ => "board-todo-due board-todo-due--upcoming"
        };
    }

    private string TodoDueRelativeLabel(DateOnly due) =>
        TodoDueRelativeText.Format(due, BoardToday());

    private DateOnly BoardToday() => Today ?? UserDay.Today;

    private HabitItem? Habit => Item as HabitItem;

    private DailyItem? Daily => Item as DailyItem;

    private TodoItem? Todo => Item as TodoItem;

    private bool IsCompleted => Item is DailyItem { IsCompleted: true } or TodoItem { IsCompleted: true };

    private int DailyStreak => Daily?.Counter ?? 0;

    private DateOnly? TodoDueDate => Todo?.TodoDueDate;

    private string TodoRepeatBadge => Todo is { } todo && TodoRepeatSchedule.HasRepeat(todo)
        ? Loc.Board["Repeats {0}", TodoRepeatSchedule.Label(todo.TodoRepeat, todo.TodoRepeatInterval).ToLowerInvariant()]
        : string.Empty;

    private string TodoRepeatTitle
    {
        get
        {
            if (Todo is not { } todo || !TodoRepeatSchedule.HasRepeat(todo))
            {
                return string.Empty;
            }

            var label = TodoRepeatSchedule.Label(todo.TodoRepeat, todo.TodoRepeatInterval).ToLowerInvariant();
            return todo.TodoRepeatEndDate is { } end
                ? Loc.Board["Repeats {0} until {1}.", label, DateFormatService.Format(end)]
                : Loc.Board["Repeats {0}.", label];
        }
    }

    private DateOnly? DailyPostponedUntil => Daily?.DailyPostponedUntil;

    private DateOnly? DailySkippedOn => Daily?.DailySkippedOn;

    private bool TrackPlus => Habit?.TrackPlus == true;

    private bool TrackMinus => Habit?.TrackMinus == true;

    private int HabitCounter => Habit?.Counter ?? 0;

    private int HabitNegativeCounter => Habit?.NegativeCounter ?? 0;

    private int? HabitTargetCount => Habit?.TargetCount;

    private HabitResetPeriod HabitResetPeriodValue => Habit?.ResetPeriod ?? HabitResetPeriod.Daily;

    private string ResetPeriodLabel => HabitResetPeriodValue switch
    {
        HabitResetPeriod.Weekly => Loc.Board["Weekly"],
        HabitResetPeriod.Monthly => Loc.Board["Monthly"],
        _ => string.Empty
    };

    private string HabitCounterTitle()
    {
        return (TrackPlus, TrackMinus) switch
        {
            (true, true) => Loc.Board["Positive logs {0} and negative logs {1}", HabitCounter, HabitNegativeCounter],
            (true, false) => Loc.Board["Positive logs {0}", HabitCounter],
            (false, true) => Loc.Board["Negative logs {0}", HabitNegativeCounter],
            _ => Loc.Board["Counters"]
        };
    }

    private bool ShouldShowItemFooter(BoardItem item)
    {
        return item.Section switch
        {
            BoardSection.Todo => item is TodoItem { TodoDueDate: not null },
            BoardSection.Habit => item is HabitItem habit
                && (habit.TrackPlus || habit.TrackMinus || habit.ResetPeriod != HabitResetPeriod.Daily
                    || HabitGoal.HasGoal(habit) || HabitSchedule.HasSchedule(habit.HabitWeekdays)),
            BoardSection.Daily => OverdueSince is not null
                || Daily?.DailySkippedOn == BoardToday()
                || (Daily?.DailyPostponedUntil is { } until && until > BoardToday()),
            _ => false
        };
    }

    private bool CanPostponeDaily()
    {
        if (Daily is not { IsCompleted: false } daily)
        {
            return false;
        }

        var today = BoardToday();
        if (daily.DailyPostponedUntil is { } until && until > today)
        {
            return false;
        }

        return DailySchedule.IsDueOnDate(daily, today);
    }

    private bool CanSkipToday()
    {
        var today = BoardToday();
        return Daily is { IsCompleted: false } daily
               && !DailySchedule.IsSkippedOn(daily, today)
               && DailySchedule.IsDueOnDate(daily, today);
    }

    private bool HasHabitGoal => Habit is { } habit && HabitGoal.HasGoal(habit);

    private bool HabitGoalMet => Habit is { } habit && HabitGoal.IsMet(habit);

    private bool HabitHasSchedule => Habit is { } habit && HabitSchedule.HasSchedule(habit.HabitWeekdays);

    private bool HabitIsDueToday => Habit is { } habit && HabitSchedule.IsDueOnDate(habit, BoardToday());

    private string HabitScheduleLabel => Habit is { } habit ? HabitSchedule.Label(habit.HabitWeekdays) : string.Empty;

    private string HabitScheduleTitle
    {
        get
        {
            if (Habit is not { } habit)
            {
                return string.Empty;
            }

            var due = HabitSchedule.IsDueOnDate(habit, BoardToday()) ? Loc.Board["Due today"] : Loc.Board["Not due today"];
            return Loc.Board["{0}. {1}", due, HabitSchedule.Label(habit.HabitWeekdays)];
        }
    }

    private int HabitGoalPercent => Habit is { } habit ? HabitGoal.ProgressPercent(habit) : 0;

    private string HabitGoalScale =>
        (HabitGoalPercent / 100.0).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    private string HabitGoalTitle =>
        Habit is { TargetCount: { } target } habit
            ? Loc.Board["{0} of {1} positive logs {2}", habit.Counter, target, HabitGoal.PeriodWord(habit.ResetPeriod)]
            : string.Empty;

    private bool CanDelayTodo()
    {
        if (Todo is not { IsCompleted: false } todo)
        {
            return false;
        }

        var today = BoardToday();
        return todo.TodoDueDate is null || todo.TodoDueDate <= today;
    }

    private string TodoDelayLabel => Todo?.TodoDueDate is null ? Loc.Board["Move to tomorrow"] : Loc.Board["Delay to tomorrow"];

    private string DelayedDateLabel(DateOnly until) =>
        until.DayNumber == BoardToday().DayNumber + 1 ? Loc.Board["tomorrow"] : DateFormatService.Format(until);

    private Task OnTitleActivate() =>
        OnAction.InvokeAsync(SelectionMode ? BoardItemAction.ToggleSelection : BoardItemAction.OpenEditor);

    private async Task OnTitleKeyDown(KeyboardEventArgs e)
    {
        // Native <button> already activates on Enter or Space. Only handle habit shortcuts here.
        if (SelectionMode || Section != BoardSection.Habit || IsBusy)
        {
            return;
        }

        if ((e.Key is "+" or "=") && TrackPlus)
        {
            await OnAction.InvokeAsync(BoardItemAction.HabitUp);
        }
        else if ((e.Key is "-" or "_" or "Subtract") && TrackMinus)
        {
            await OnAction.InvokeAsync(BoardItemAction.HabitDown);
        }
    }

    private string GetTitleAriaLabel()
    {
        if (SelectionMode)
        {
            return IsSelected ? Loc.Board["Deselect {0}", Item.Title] : Loc.Board["Select {0}", Item.Title];
        }

        if (Section == BoardSection.Habit)
        {
            if (TrackPlus && TrackMinus)
            {
                return Loc.Board["Open details for {0}. Press plus to log positive. Press minus to log negative.", Item.Title];
            }
            if (TrackPlus)
            {
                return Loc.Board["Open details for {0}. Press plus to log positive.", Item.Title];
            }
            if (TrackMinus)
            {
                return Loc.Board["Open details for {0}. Press minus to log negative.", Item.Title];
            }
        }

        return Loc.Board["Open details for {0}", Item.Title];
    }

    private string? GetTitleKeyShortcuts()
    {
        if (SelectionMode || Section != BoardSection.Habit)
        {
            return null;
        }

        return (TrackPlus, TrackMinus) switch
        {
            (true, true) => "+ -",
            (true, false) => "+",
            (false, true) => "-",
            _ => null
        };
    }
}
