#pragma warning disable S8949, S6966, IDE0028, IDE0042, CA1859
using System.Globalization;

using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Microsoft.AspNetCore.Components.Web;

using MudBlazor;

namespace App.Shared.RCL.Components;

public partial class UpcomingPanel
{
    private void SelectDay(DateOnly date)
    {
        _selected = date;
        _visibleYear = date.Year;
        _visibleMonth = date.Month;
        RebuildCaches();
        SyncDateToUrl(date);
    }

    private void SyncDateToUrl(DateOnly date)
    {
        try
        {
            Nav.NavigateTo($"upcoming?date={CalDateKey(date)}", replace: true);
        }
        catch (Exception)
        {
            // Navigation is best effort. The local selection already changed.
        }
    }

    private void OnMonthCellKeyDown(KeyboardEventArgs e, DateOnly date)
    {
        var weekOffset = ((int)date.DayOfWeek - (int)_weekStartDay + 7) % 7;
        DateOnly? next = e.Key switch
        {
            "ArrowLeft" => date.AddDays(-1),
            "ArrowRight" => date.AddDays(1),
            "ArrowUp" => date.AddDays(-7),
            "ArrowDown" => date.AddDays(7),
            "Home" => date.AddDays(-weekOffset),
            "End" => date.AddDays(6 - weekOffset),
            _ => null
        };
        if (next is null)
        {
            return;
        }

        SelectDay(next.Value);
        _pendingFocusDate = next.Value;
    }

    private void PrevDay() => SelectDay(_selected.AddDays(-1));
    private void NextDay() => SelectDay(_selected.AddDays(1));

    private void Prev()
    {
        if (_view == CalView.Month)
        {
            PrevMonth();
        }
        else
        {
            SelectDay(_selected.AddDays(_view == CalView.Day ? -1 : -7));
        }
    }

    private void Next()
    {
        if (_view == CalView.Month)
        {
            NextMonth();
        }
        else
        {
            SelectDay(_selected.AddDays(_view == CalView.Day ? 1 : 7));
        }
    }

    private void PrevMonth()
    {
        var first = new DateOnly(_visibleYear, _visibleMonth, 1).AddMonths(-1);
        _visibleYear = first.Year;
        _visibleMonth = first.Month;
        RebuildCaches();
    }

    private void NextMonth()
    {
        var first = new DateOnly(_visibleYear, _visibleMonth, 1).AddMonths(1);
        _visibleYear = first.Year;
        _visibleMonth = first.Month;
        RebuildCaches();
    }

    private void GoToday()
    {
        _visibleYear = _today.Year;
        _visibleMonth = _today.Month;
        _selected = _today;
        RebuildCaches();
    }

    private DateOnly MonthGridStart()
    {
        var first = new DateOnly(_visibleYear, _visibleMonth, 1);
        var lead = ((int)first.DayOfWeek - (int)_weekStartDay + 7) % 7;
        return first.AddDays(-lead);
    }

    private List<DateOnly> GridCells()
    {
        var start = MonthGridStart();
        return Enumerable.Range(0, 42).Select(start.AddDays).ToList();
    }

    private List<List<DateOnly>> GridWeeks()
    {
        var start = MonthGridStart();
        return [.. Enumerable.Range(0, 6)
            .Select(week => Enumerable.Range(0, 7)
                .Select(day => start.AddDays((week * 7) + day))
                .ToList())];
    }

    private DateOnly MonthFocusDate()
    {
        var start = MonthGridStart();
        return _selected >= start && _selected < start.AddDays(42)
            ? _selected
            : new DateOnly(_visibleYear, _visibleMonth, 1);
    }

    private static string CalDateKey(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private List<DateOnly> WeekCells() => Enumerable.Range(0, 7).Select(WeekStart.AddDays).ToList();

    private List<DateOnly> DayStripCells() => Enumerable.Range(-3, 7).Select(_selected.AddDays).ToList();

    private List<DateOnly> RangeCells() => WeekCells();

    private string GridAriaLabel => Loc.Stats["Week of {0} calendar", WeekRangeTitle];

    private List<string> OrderedWeekdayLabels()
    {
        List<string> labels = [];
        for (var i = 0; i < 7; i++)
        {
            var dow = (DayOfWeek)(((int)_weekStartDay + i) % 7);
            labels.Add(CultureInfo.CurrentCulture.DateTimeFormat.AbbreviatedDayNames[(int)dow]);
        }
        return labels;
    }

    private IReadOnlyList<DailyItem> CellDailies(DateOnly date)
    {
        if (!ShowDailies || _snapshot is null)
        {
            return [];
        }
        if (_cellCache.TryGetValue(date, out var bucket))
        {
            return bucket.Dailies;
        }
        return [.. _snapshot.Dailies
            .Where(d => DailySchedule.IsScheduledOrPostponedOn(d, date)
                        && (date != _today || !DailySchedule.IsSkippedOn(d, _today)))
            .OrderBy(d => d.Title, StringComparer.Ordinal)];
    }

    private IReadOnlyList<TodoItem> CellTodos(DateOnly date)
    {
        if (!ShowTodos || _snapshot is null)
        {
            return [];
        }
        if (_cellCache.TryGetValue(date, out var bucket))
        {
            return bucket.Todos;
        }
        return [.. _snapshot.Todos
            .Where(t => UpcomingSchedule.TodoAppearsOn(t, date, _today))
            .OrderBy(t => t.Title, StringComparer.Ordinal)];
    }

    private static string DailyHint(DailyItem d) => $"{d.Title} ({UpcomingSchedule.DescribeDaily(d)})";

    private List<CalChip> CellChips(DateOnly date, IReadOnlyList<DailyItem> dailies, IReadOnlyList<TodoItem> todos)
    {
        List<CalChip> chips = [];
        chips.AddRange(dailies.Select(d => new CalChip(d.Title, DailyHint(d), false, IsCheckedToday(d), false)));
        chips.AddRange(todos.Select(t => new CalChip(t.Title, TodoHint(t, date), true, false, false)));
        return chips;
    }

    /// <summary>A forecast occurrence names the repeat instead of the stored due date.</summary>
    private string TodoHint(TodoItem todo, DateOnly date)
    {
        if (UpcomingSchedule.IsCurrentTodoOccurrence(todo, date))
        {
            return $"{todo.Title} ({TodoDueRelativeText.Format(date, _today)})";
        }

        return Loc.Stats["{0} (repeats {1})", todo.Title, TodoRepeatSchedule.Label(todo.TodoRepeat, todo.TodoRepeatInterval).ToLowerInvariant()];
    }

    private static string TodoRepeatLabel(TodoItem todo) =>
        TodoRepeatSchedule.Label(todo.TodoRepeat, todo.TodoRepeatInterval).ToLowerInvariant();

    /// <summary>
    /// Month cells collapse repeating dailies into one routine chip. Month cells show at most
    /// two to-dos. Week cells keep every item.
    /// </summary>
    private List<CalChip> MonthChips(DateOnly date, IReadOnlyList<DailyItem> dailies, IReadOnlyList<TodoItem> todos)
    {
        if (_filter == UpcomingFilter.Dailies)
        {
            return CellChips(date, dailies, []);
        }
        List<CalChip> chips = [];
        if (ShowDailies && dailies.Count > 0)
        {
            if (dailies.Count == 1)
            {
                var d = dailies[0];
                chips.Add(new CalChip(d.Title, DailyHint(d), false, IsCheckedToday(d), false));
            }
            else
            {
                var hint = string.Join(", ", dailies.Take(6).Select(d => $"{d.Title} ({UpcomingSchedule.DescribeDaily(d)})"));
                chips.Add(new CalChip(Loc.Stats["{0} dailies", dailies.Count], hint, false, false, true));
            }
        }
        var visibleTodos = todos.Take(2).Select(t => new CalChip(t.Title, TodoHint(t, date), true, false, false));
        chips.AddRange(visibleTodos);
        return chips;
    }

    /// <summary>
    /// Overflow count without rebuilding chip lists. The total mirrors
    /// <see cref="MonthChips"/>. Routine collapse compresses dailies to one.
    /// The Dailies filter keeps every daily.
    /// </summary>
    private int MonthOverflowCount(IReadOnlyList<DailyItem> dailies, IReadOnlyList<TodoItem> todos, int shown)
    {
        int total;
        if (_filter == UpcomingFilter.Dailies)
        {
            total = dailies.Count;
        }
        else if (dailies.Count > 1)
        {
            total = todos.Count + 1;
        }
        else
        {
            total = dailies.Count + todos.Count;
        }
        return Math.Max(0, total - shown);
    }

    private static string ChipClass(CalChip chip)
    {
        var cls = chip.IsTodo ? "cal-chip--todo" : "cal-chip--daily";
        if (chip.Done)
        {
            cls += " cal-chip--done";
        }
        if (chip.IsRoutine)
        {
            cls += " cal-chip--routine";
        }
        return cls;
    }

    private static string ChipLabel(CalChip chip) => chip.Title;

    private string CellClass(DateOnly date)
    {
        var cls = "cal-cell";
        if (_view == CalView.Month && date.Month != _visibleMonth)
        {
            cls += " cal-cell--outside";
        }
        if (date == _today)
        {
            cls += " cal-cell--today";
        }
        if (date == _selected)
        {
            cls += " cal-cell--selected";
        }
        if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday
            && date != _today && date != _selected)
        {
            cls += " cal-cell--weekend";
        }
        if (CellDailies(date).Count + CellTodos(date).Count >= 4)
        {
            cls += " cal-cell--busy";
        }
        return cls;
    }

    private string DayLabel(DateOnly date)
    {
        var offset = date.DayNumber - _today.DayNumber;
        return offset switch
        {
            0 => Loc.Stats["Today"],
            1 => Loc.Stats["Tomorrow"],
            -1 => Loc.Stats["Yesterday"],
            _ => date.ToString("dddd", CultureInfo.CurrentCulture),
        };
    }

    private string CellAria(DateOnly date, IReadOnlyList<DailyItem> dailies, IReadOnlyList<TodoItem> todos)
    {
        var total = dailies.Count + todos.Count;
        if (total == 0)
        {
            return Loc.Stats["{0}, {1}, no items", DayLabel(date), FormatDate(date)];
        }
        var names = dailies.Select(d => d.Title).Concat(todos.Select(t => t.Title)).Take(2).ToList();
        var suffix = total > names.Count ? " " + Loc.Stats["and {0} more", total - names.Count] : string.Empty;
        return Loc.Stats["{0}, {1}, {2} items: {3}", DayLabel(date), FormatDate(date), total, string.Join(", ", names)] + suffix;
    }

    private string ViewBtnClass(CalView v) => _view == v ? "cal-seg__btn cal-seg__btn--active" : "cal-seg__btn";
    private string FilterBtnClass(UpcomingFilter f) => _filter == f ? "cal-seg__btn cal-seg__btn--active" : "cal-seg__btn";

}
