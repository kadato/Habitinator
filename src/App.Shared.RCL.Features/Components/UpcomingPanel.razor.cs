#pragma warning disable S8949, S6966, IDE0028, IDE0042, CA1859
using System.Globalization;

using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

using MudBlazor;

namespace App.Shared.RCL.Components;

public partial class UpcomingPanel : IDisposable
{
    private enum UpcomingFilter { All, Dailies, Todos }
    private enum CalView { Day, Week, Month }

    private sealed record CalChip(string Title, string Hint, bool IsTodo, bool Done, bool IsRoutine);

    private bool _loading = true;
    private string? _error;
    private DateOnly _today;
    private BoardSnapshot? _snapshot;
    private IReadOnlyList<TodoItem> _overdue = [];
    private UpcomingFilter _filter = UpcomingFilter.All;
    private CalView _view = CalView.Day;
    private bool _bulkMoving;
    private readonly HashSet<Guid> _busy = [];
    private int _todayDailyScheduled;
    private int _todayDailyDone;
    private int _todayTodoTotal;
    private int _todayTodoDone;
    private int _todayRemainingCache;
    private int _selectedAllDailies;
    private int _selectedAllTodos;
    private DayOfWeek _weekStartDay = DayOfWeek.Monday;
    private IReadOnlyList<DailyItem> _selectedDailiesCache = [];
    private IReadOnlyList<TodoItem> _selectedTodosCache = [];
    private Dictionary<DateOnly, (IReadOnlyList<DailyItem> Dailies, IReadOnlyList<TodoItem> Todos)> _cellCache = new();
    private int _visibleYear;
    private int _visibleMonth;
    private DateOnly _selected;
    private bool _calInit;
    private bool _addingTodo;
    private string _newTodoTitle = string.Empty;

    [Inject] private NavigationManager Nav { get; set; } = default!;
    [Inject] private IDialogService Dialogs { get; set; } = default!;
    [Inject] private IUndoService UndoService { get; set; } = default!;
    [Inject] private IUserPreferencesService PreferencesService { get; set; } = default!;
    [Inject] private IUserDayService UserDay { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;

    private ElementReference _calBodyRef;
    private DotNetObjectReference<UpcomingPanel>? _swipeRef;
    private bool _swipeInit;
    private DateOnly? _pendingFocusDate;

    private bool ShowDailies => _filter != UpcomingFilter.Todos;
    private bool ShowTodos => _filter != UpcomingFilter.Dailies;
    private bool HasOverdueCard => ShowTodos && _overdue.Count > 0;
    private int OverdueCount => _overdue.Count;

    private const int OverduePageSize = 4;
    private bool _showAllOverdue;
    private IReadOnlyList<TodoItem> GetVisibleOverdue() => _showAllOverdue ? _overdue : _overdue.Take(OverduePageSize).ToList();

    private void ToggleOverdueExpanded() => _showAllOverdue = !_showAllOverdue;

    private int TodayRemaining => _todayRemainingCache;

    private int TodayDailyPct => _todayDailyScheduled == 0 ? 100 : (int)Math.Round(100.0 * _todayDailyDone / _todayDailyScheduled);
    private int TodayTodoPct => _todayTodoTotal == 0 ? 100 : (int)Math.Round(100.0 * _todayTodoDone / _todayTodoTotal);

    private int FilterAllCount => _selectedAllDailies + _selectedAllTodos;

    private int FilterDailiesCount => _selectedAllDailies;

    private int FilterTodosCount => _selectedAllTodos;

    private string MonthTitle => new DateOnly(_visibleYear, _visibleMonth, 1).ToString("MMMM yyyy", CultureInfo.CurrentCulture);
    private DateOnly WeekStart
    {
        get
        {
            var diff = ((int)_selected.DayOfWeek - (int)_weekStartDay + 7) % 7;
            return _selected.AddDays(-diff);
        }
    }
    private string WeekRangeTitle
    {
        get
        {
            var s = WeekStart;
            var e = s.AddDays(6);
            return s.Year != e.Year
                ? $"{s:MMM d, yyyy} - {e:MMM d, yyyy}"
                : $"{s:MMM d} - {e:MMM d}, {e:yyyy}";
        }
    }
    private string StepperLabel => _view switch
    {
        CalView.Day => Math.Abs(_selected.DayNumber - _today.DayNumber) <= 1
            ? SelectedLabel
            : _selected.ToString("ddd, MMM d", CultureInfo.CurrentCulture),
        CalView.Week => WeekRangeTitle,
        _ => MonthTitle,
    };
    private string PrevLabel => _view switch
    {
        CalView.Day => Loc.Stats["Previous day"],
        CalView.Week => Loc.Stats["Previous week"],
        _ => Loc.Stats["Previous month"],
    };
    private string NextLabel => _view switch
    {
        CalView.Day => Loc.Stats["Next day"],
        CalView.Week => Loc.Stats["Next week"],
        _ => Loc.Stats["Next month"],
    };
    private string SelectedAnchorId => $"upcoming-day-{CalDateKey(_selected)}";

    private string HeadlineText
    {
        get
        {
            // The overdue clause checks ShowTodos first. Under the Dailies
            // filter there is no overdue card to act on.
            if (ShowTodos && OverdueCount > 0 && TodayRemaining > 0)
            {
                return Loc.Stats["{0} overdue, {1} due today", OverdueCount, TodayRemaining];
            }
            if (ShowTodos && OverdueCount > 0)
            {
                return Loc.Stats["{0} overdue to catch up on", OverdueCount];
            }
            if (TodayRemaining > 0)
            {
                return Loc.Stats["{0} to do today", TodayRemaining];
            }
            return Loc.Stats["Nothing due today"];
        }
    }

    private IReadOnlyList<DailyItem> SelectedDailies => _selectedDailiesCache;

    private IReadOnlyList<TodoItem> SelectedTodos => _selectedTodosCache;

    private int SelectedVisibleCount => SelectedDailies.Count + SelectedTodos.Count;

    private string EmptyDayText => (_selectedAllDailies + _selectedAllTodos) > 0
        ? Loc.Stats["No matches for this filter."]
        : Loc.Stats["Nothing scheduled."];

    private string SelectedLabel => DayLabel(_selected);

    protected override async Task OnInitializedAsync()
    {
        await UserDay.InitializeAsync();
        Nav.LocationChanged += OnLocationChanged;
        UserDay.DayChanged += OnUserDayChanged;
        await LoadPreferencesAsync();
        ApplyQueryDate();
        await LoadAsync();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // The swipe area mounts with the loaded calendar, not on first paint.
        if (!_loading && _error is null && !_swipeInit && _calBodyRef.Context is not null)
        {
            _swipeInit = true;
            try
            {
                await JS.InvokeVoidAsync("habitinatorLoadScript", "_content/App.Shared.RCL/js/boardSwipe.js");
                _swipeRef ??= DotNetObjectReference.Create(this);
                await JS.InvokeVoidAsync("HabitinatorBoardSwipe.init", _calBodyRef, _swipeRef, "OnUpcomingSwipeAsync", true);
            }
            catch (Exception ex) when (ex is JSDisconnectedException or JSException or TaskCanceledException or InvalidOperationException)
            {
                // Ignored during page navigation or hot reload.
                _swipeInit = false;
            }
        }

        if (_pendingFocusDate is { } pending)
        {
            _pendingFocusDate = null;
            try
            {
                await JS.InvokeVoidAsync("habitinatorLoadScript", "_content/App.Shared.RCL/js/upcomingCalendar.js");
                await JS.InvokeVoidAsync("focusUpcomingDay", CalDateKey(pending));
            }
            catch (Exception ex) when (ex is JSDisconnectedException or JSException or TaskCanceledException or InvalidOperationException)
            {
                // Focus is best effort. The roving tabindex still moves with the selection.
            }
        }
    }

    /// <summary>
    /// HabitinatorBoardSwipe calls this on a horizontal swipe over the calendar.
    /// Left means next. Right means previous. The chevron buttons work the same way.
    /// </summary>
    [JSInvokable]
    public Task OnUpcomingSwipeAsync(int direction)
    {
        if (direction > 0)
        {
            Next();
        }
        else
        {
            Prev();
        }

        StateHasChanged();
        return Task.CompletedTask;
    }

    private void OnLocationChanged(object? sender, LocationChangedEventArgs e)
    {
        if (ApplyQueryDate())
        {
            RebuildCaches();
            _ = InvokeAsync(StateHasChanged);
        }
    }

    private bool ApplyQueryDate()
    {
        try
        {
            var uri = Nav.ToAbsoluteUri(Nav.Uri);
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query);
            if (query.TryGetValue("date", out var rawValues))
            {
                var raw = rawValues.ToString().Trim();
                if (!string.IsNullOrWhiteSpace(raw)
                    && DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                {
                    _selected = parsed;
                    _visibleYear = parsed.Year;
                    _visibleMonth = parsed.Month;
                    _calInit = true;
                    return true;
                }
            }
        }
        catch
        {
            // Query parsing is best effort.
        }

        return false;
    }

    private async Task ReloadAsync()
    {
        _loading = true;
        _error = null;
        StateHasChanged();
        await LoadAsync();
    }

    private async Task RefreshAsync()
    {
        if (_snapshot is null)
        {
            await LoadAsync();
            return;
        }
        var snapshot = await BoardData.GetSnapshotAsync();
        ApplySnapshot(snapshot);
    }

    private void ApplySnapshot(BoardSnapshot snapshot)
    {
        _snapshot = snapshot;
        _today = UserDay.Today;
        _overdue = UpcomingSchedule.GetOverdueTodos(snapshot, _today);
        _todayDailyScheduled = snapshot.Dailies.Count(d =>
            DailySchedule.IsScheduledOrPostponedOn(d, _today) && !DailySchedule.IsSkippedOn(d, _today));
        _todayDailyDone = snapshot.Dailies.Count(d =>
            DailySchedule.IsScheduledOrPostponedOn(d, _today) && DailySchedule.IsCompleteForDate(d, _today));
        var todayTodos = snapshot.Todos.Where(t => t.TodoDueDate == _today).ToList();
        _todayTodoTotal = todayTodos.Count;
        _todayTodoDone = todayTodos.Count(t => t.IsCompleted);
        if (!_calInit)
        {
            _visibleYear = _today.Year;
            _visibleMonth = _today.Month;
            _selected = _today;
            _calInit = true;
        }
        RebuildCaches();
    }

    private void RebuildCaches()
    {
        var snapshot = _snapshot;
        if (snapshot is null)
        {
            ClearCaches();
            return;
        }
        if (!EnsureVisibleMonth())
        {
            return;
        }

        var showDailies = ShowDailies;
        var showTodos = ShowTodos;
        RefreshTodayRemainingCache(snapshot, showDailies, showTodos);
        _cellCache = BuildCellCache(snapshot, showDailies, showTodos);
        RefreshSelectedCaches(snapshot, showDailies, showTodos);
    }

    private void ClearCaches()
    {
        _todayRemainingCache = 0;
        _selectedDailiesCache = [];
        _selectedTodosCache = [];
        _cellCache = new();
    }

    /// <summary>Seeds the visible month from today when the calendar has no month yet.</summary>
    private bool EnsureVisibleMonth()
    {
        if (_visibleYear > 0 && _visibleMonth > 0)
        {
            return true;
        }
        if (_today == default)
        {
            return false;
        }

        _visibleYear = _today.Year;
        _visibleMonth = _today.Month;
        if (_selected == default)
        {
            _selected = _today;
        }

        return true;
    }

    private void RefreshTodayRemainingCache(BoardSnapshot snapshot, bool showDailies, bool showTodos)
    {
        _todayRemainingCache = (showDailies ? snapshot.Dailies.Count(d => DailySchedule.IsDueOnDate(d, _today)) : 0)
            + (showTodos ? snapshot.Todos.Count(t => !t.IsCompleted && t.TodoDueDate == _today) : 0);
    }

    private Dictionary<DateOnly, (IReadOnlyList<DailyItem> Dailies, IReadOnlyList<TodoItem> Todos)> BuildCellCache(
        BoardSnapshot snapshot,
        bool showDailies,
        bool showTodos)
    {
        var allDates = CellDatesForView();
        var byDate = new Dictionary<DateOnly, (List<DailyItem> Dailies, List<TodoItem> Todos)>(allDates.Count);
        foreach (var date in allDates)
        {
            byDate[date] = ([], []);
        }
        if (showDailies)
        {
            AddDailiesToCells(snapshot, allDates, byDate);
        }
        if (showTodos)
        {
            AddTodosToCells(snapshot, allDates, byDate);
        }

        SortCellBuckets(byDate);
        return ToReadOnlyCellCache(byDate);
    }

    /// <summary>Builds only the dates the current view renders. Day and Week need a strip, not the 42 cells of the month grid.</summary>
    private HashSet<DateOnly> CellDatesForView() => _view switch
    {
        CalView.Month => new HashSet<DateOnly>(GridCells()),
        CalView.Week => new HashSet<DateOnly>(WeekCells()),
        _ => new HashSet<DateOnly>(DayStripCells())
    };

    private static void AddDailiesToCells(
        BoardSnapshot snapshot,
        HashSet<DateOnly> allDates,
        Dictionary<DateOnly, (List<DailyItem> Dailies, List<TodoItem> Todos)> byDate)
    {
        foreach (var item in snapshot.Dailies)
        {
            foreach (var date in allDates.Where(date => DailySchedule.IsScheduledOrPostponedOn(item, date)))
            {
                byDate[date].Dailies.Add(item);
            }
        }
    }

    private void AddTodosToCells(
        BoardSnapshot snapshot,
        HashSet<DateOnly> allDates,
        Dictionary<DateOnly, (List<DailyItem> Dailies, List<TodoItem> Todos)> byDate)
    {
        foreach (var todo in snapshot.Todos)
        {
            foreach (var date in allDates.Where(date => UpcomingSchedule.TodoAppearsOn(todo, date, _today)))
            {
                byDate[date].Todos.Add(todo);
            }
        }
    }

    private static void SortCellBuckets(Dictionary<DateOnly, (List<DailyItem> Dailies, List<TodoItem> Todos)> byDate)
    {
        foreach (var k in byDate.Keys.ToList())
        {
            var b = byDate[k];
            b.Dailies.Sort((a, b2) => string.Compare(a.Title, b2.Title, StringComparison.Ordinal));
            b.Todos.Sort((a, b2) => string.Compare(a.Title, b2.Title, StringComparison.Ordinal));
        }
    }

    private static Dictionary<DateOnly, (IReadOnlyList<DailyItem> Dailies, IReadOnlyList<TodoItem> Todos)> ToReadOnlyCellCache(
        Dictionary<DateOnly, (List<DailyItem> Dailies, List<TodoItem> Todos)> byDate)
    {
        var next = new Dictionary<DateOnly, (IReadOnlyList<DailyItem> Dailies, IReadOnlyList<TodoItem> Todos)>(byDate.Count);
        foreach (var kv in byDate)
        {
            next[kv.Key] = (kv.Value.Dailies, kv.Value.Todos);
        }

        return next;
    }

    private void RefreshSelectedCaches(BoardSnapshot snapshot, bool showDailies, bool showTodos)
    {
        List<DailyItem> allDailiesForSelected = [.. snapshot.Dailies
            .Where(d => DailySchedule.IsScheduledOrPostponedOn(d, _selected)
                        && (_selected != _today || !DailySchedule.IsSkippedOn(d, _today)))
            .OrderBy(d => d.Title, StringComparer.Ordinal)];
        List<TodoItem> allTodosForSelected = [.. snapshot.Todos
            .Where(t => UpcomingSchedule.TodoAppearsOn(t, _selected, _today))
            .OrderBy(t => t.Title, StringComparer.Ordinal)];
        _selectedAllDailies = allDailiesForSelected.Count;
        _selectedAllTodos = allTodosForSelected.Count;
        _selectedDailiesCache = showDailies ? allDailiesForSelected : [];
        _selectedTodosCache = showTodos ? allTodosForSelected : [];
    }

    private async Task LoadAsync()
    {
        try
        {
            await DateFormatService.InitializeAsync();
            var snapshot = await BoardData.GetSnapshotAsync();
            ApplySnapshot(snapshot);
        }
        catch (Exception ex)
        {
            _error = ex.Message;
            try { await Notifier.NotifyAsync(Loc.Stats["Couldn't load schedule. Try again."], Severity.Error); } catch (Exception) { /* Best-effort toast. Fallback UI already indicates the failure. */ }
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task LoadPreferencesAsync()
    {
        await LoadPersistedViewStateAsync();
        try
        {
            var prefs = await PreferencesService.GetAsync();
            _weekStartDay = prefs.WeekStartDay;
        }
        catch
        {
            _weekStartDay = DayOfWeek.Monday;
        }
    }

    private void SetFilter(UpcomingFilter filter)
    {
        _filter = filter;
        RebuildCaches();
        _ = PersistViewStateAsync();
    }

    private void SetView(CalView view)
    {
        _view = view;
        RebuildCaches();
        _ = PersistViewStateAsync();
    }

    private async Task LoadPersistedViewStateAsync()
    {
        UpcomingViewState? state;
        try
        {
            state = await ViewState.GetAsync();
        }
        catch (Exception)
        {
            return;
        }

        if (state is null)
        {
            return;
        }

        if (Enum.TryParse<CalView>(state.View, ignoreCase: true, out var view))
        {
            _view = view;
        }
        else if (string.Equals(state.View, "Next7", StringComparison.OrdinalIgnoreCase))
        {
            // Retired rolling view maps to the calendar week.
            _view = CalView.Week;
        }

        if (Enum.TryParse<UpcomingFilter>(state.Filter, ignoreCase: true, out var filter))
        {
            _filter = filter;
        }
    }

    private async Task PersistViewStateAsync()
    {
        try
        {
            await ViewState.SetAsync(new UpcomingViewState(_view.ToString(), _filter.ToString()));
        }
        catch (Exception)
        {
            // Ignored. The view does not persist.
        }
    }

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

    private static string TodoCompleteLabel(TodoItem todo) => Loc.Stats["Mark {0} complete", todo.Title];

    private bool IsBusy(Guid id) => _busy.Contains(id);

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

    private bool IsCheckedToday(DailyItem daily) =>
        DailySchedule.IsCompletedForToday(daily.DailyLastCompletedOn, daily.IsCompleted, _today);

    private string MoveOverdueLabel()
    {
        if (_bulkMoving)
        {
            return Loc.Stats["Moving…"];
        }

        return _overdue.Count == 1
            ? Loc.Stats["Move 1 to today"]
            : Loc.Stats["Move all {0} to today", _overdue.Count];
    }

    private async Task ToggleTodayAsync(DailyItem daily)
    {
        if (!_busy.Add(daily.Id))
        {
            return;
        }

        try
        {
            await BoardData.ToggleItemAsync(BoardSection.Daily, daily.Id);
            await RefreshAsync();
        }
        catch (Exception)
        {
            await Notifier.NotifyAsync(Loc.Stats["Couldn't update daily. Try again."], Severity.Error);
        }
        finally
        {
            _busy.Remove(daily.Id);
        }
    }

    private async Task ToggleTodoAsync(TodoItem todo)
    {
        if (!_busy.Add(todo.Id))
        {
            return;
        }
        try
        {
            await BoardData.ToggleItemAsync(BoardSection.Todo, todo.Id);
            await RefreshAsync();
        }
        catch (Exception)
        {
            await Notifier.NotifyAsync(Loc.Stats["Couldn't update to-do. Try again."], Severity.Error);
        }
        finally
        {
            _busy.Remove(todo.Id);
        }
    }

    private async Task ShiftTodoAsync(TodoItem todo, int days)
    {
        if (todo.TodoDueDate is null || !_busy.Add(todo.Id))
        {
            return;
        }
        try
        {
            var next = todo.TodoDueDate.Value.AddDays(days);
            var args = UpdateTodoArgs.From(todo).WithDueDate(next);
            await BoardData.UpdateTodoAsync(todo.Id, args);
            await RefreshAsync();
        }
        catch (Exception)
        {
            await Notifier.NotifyAsync(Loc.Stats["Couldn't move to-do. Try again."], Severity.Error);
        }
        finally
        {
            _busy.Remove(todo.Id);
        }
    }

    private async Task MoveTodoToTodayAsync(TodoItem todo) => await MoveTodoToDateAsync(todo, _today);

    private async Task MoveTodoToDateAsync(TodoItem todo, DateOnly date)
    {
        if (!_busy.Add(todo.Id))
        {
            return;
        }
        try
        {
            var args = UpdateTodoArgs.From(todo).WithDueDate(date);
            await BoardData.UpdateTodoAsync(todo.Id, args);
            await RefreshAsync();
        }
        catch (Exception)
        {
            await Notifier.NotifyAsync(Loc.Stats["Couldn't move to-do. Try again."], Severity.Error);
        }
        finally
        {
            _busy.Remove(todo.Id);
        }
    }

    private async Task MoveOverdueToTodayAsync()
    {
        if (_bulkMoving || _overdue.Count == 0)
        {
            return;
        }
        var count = _overdue.Count;
        if (count > 3)
        {
            var confirmed = await Dialogs.ShowMessageBoxAsync(
                Loc.Stats["Move {0} overdue to-dos to today?", count],
                Loc.Stats["All selected to-dos become due today. You can still move the to-dos back one by one."],
                Loc.Stats["Move all"],
                null,
                Loc.Stats["Cancel"]);
            if (confirmed != true)
            {
                return;
            }
        }
        _bulkMoving = true;
        try
        {
            // One undo entry for the whole move: the data service registers an
            // undo per update, and the batch collapses them into a single
            // "Moved N overdue to-dos to today" snackbar with an Undo button.
            using (UndoService.BeginBatch(Loc.Stats["Moved {0} overdue to-dos to today", count]))
            {
                foreach (var todo in _overdue)
                {
                    var args = UpdateTodoArgs.From(todo).WithDueDate(_today);
                    await BoardData.UpdateTodoAsync(todo.Id, args);
                }
            }
            await RefreshAsync();
        }
        catch (Exception)
        {
            await Notifier.NotifyAsync(Loc.Stats["Couldn't move overdue. Try again."], Severity.Error);
        }
        finally
        {
            _bulkMoving = false;
        }
    }

    private async Task OpenTodoEditorAsync(TodoItem todo)
    {
        try
        {
            var parameters = new DialogParameters<EditTodoDialog> { { x => x.Item, todo } };
            var dialog = await Dialogs.ShowAsync<EditTodoDialog>(string.Empty, parameters, DialogDefaults.SmallEditor);
            await dialog.Result;
            await RefreshAsync();
        }
        catch (Exception)
        {
            await Notifier.NotifyAsync(Loc.Stats["Couldn't open editor."], Severity.Error);
        }
    }

    private async Task OpenDailyEditorAsync(DailyItem daily)
    {
        try
        {
            var parameters = new DialogParameters<EditDailyDialog> { { x => x.Item, daily } };
            var dialog = await Dialogs.ShowAsync<EditDailyDialog>(string.Empty, parameters, DialogDefaults.SmallEditor);
            await dialog.Result;
            await RefreshAsync();
        }
        catch (Exception)
        {
            await Notifier.NotifyAsync(Loc.Stats["Couldn't open editor."], Severity.Error);
        }
    }

    private async Task AddTodoQuickAsync()
    {
        if (_addingTodo)
        {
            return;
        }
        var rawTitle = _newTodoTitle.Trim();
        if (string.IsNullOrWhiteSpace(rawTitle))
        {
            return;
        }
        var (title, tags, parsedDue, priority) = BoardQuickAddParser.ParseInlineTitle(rawTitle, _selected);
        _addingTodo = true;
        try
        {
            // Inline capture: the title is known upfront, so one create plus
            // the due-date patch produces exactly the row the user typed.
            // No editor round-trip, no junk row when abandoned.
            // One batch so a single undo reverts the whole add.
            using (UndoService.BeginBatch(Loc.Stats["Added \"{0}\"", title]))
            {
                await BoardQuickAdd.CreateWithDetailsAsync(
                    BoardData,
                    BoardSection.Todo,
                    title,
                    tags,
                    parsedDue,
                    defaultDueDate: _selected,
                    priority: priority);
            }
            _newTodoTitle = string.Empty;
            await RefreshAsync();
        }
        catch (Exception)
        {
            await Notifier.NotifyAsync(Loc.Stats["Couldn't add to-do. Try again."], Severity.Error);
        }
        finally
        {
            _addingTodo = false;
        }
    }

    private string ViewBtnClass(CalView v) => _view == v ? "cal-seg__btn cal-seg__btn--active" : "cal-seg__btn";
    private string FilterBtnClass(UpcomingFilter f) => _filter == f ? "cal-seg__btn cal-seg__btn--active" : "cal-seg__btn";

    private string FormatDate(DateOnly date)
    {
        try
        {
            return DateFormatService.Format(date);
        }
        catch
        {
            return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
    }

    private void OnUserDayChanged(object? sender, EventArgs e)
    {
        _ = InvokeAsync(RefreshIfDayChangedAsync);
    }

    private async Task RefreshIfDayChangedAsync()
    {
        if (_snapshot is null)
        {
            return;
        }

        var today = UserDay.Today;
        if (today == _today)
        {
            return;
        }

        try
        {
            await RefreshAsync();
            StateHasChanged();
        }
        catch
        {
            // Keep the current view. The next day change retries.
        }
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            Nav.LocationChanged -= OnLocationChanged;
            UserDay.DayChanged -= OnUserDayChanged;
            _swipeRef?.Dispose();
            _swipeRef = null;
        }
    }
}
