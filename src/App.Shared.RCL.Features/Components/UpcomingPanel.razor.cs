#pragma warning disable CA1859 // Private helpers expose collection interfaces to the Razor markup.
using System.Globalization;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.Extensions.Logging;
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
    private readonly HashSet<Guid> _openedMenus = [];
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
    private Dictionary<DateOnly, (IReadOnlyList<DailyItem> Dailies, IReadOnlyList<TodoItem> Todos)> _cellCache = [];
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
    [Inject] private IServiceProvider Services { get; set; } = default!;
    private IRemoteBoardRefreshService? _remoteBoardRefresh;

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
    private IReadOnlyList<TodoItem> GetVisibleOverdue() =>
        _showAllOverdue || _overdue.Count <= OverduePageSize
            ? _overdue
            : [.. _overdue.Take(OverduePageSize)];

    private void ToggleOverdueExpanded() => _showAllOverdue = !_showAllOverdue;

    private int TodayRemaining => _todayRemainingCache;

    private int TodayDailyPct => _todayDailyScheduled == 0 ? 100 : (int)Math.Round(100.0 * _todayDailyDone / _todayDailyScheduled);
    private int TodayTodoPct => _todayTodoTotal == 0 ? 100 : (int)Math.Round(100.0 * _todayTodoDone / _todayTodoTotal);
    private string TodayDailyScale => (TodayDailyPct / 100.0).ToString("0.###", CultureInfo.InvariantCulture);
    private string TodayTodoScale => (TodayTodoPct / 100.0).ToString("0.###", CultureInfo.InvariantCulture);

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
        Nav.LocationChanged += OnLocationChanged;
        UserDay.DayChanged += OnUserDayChanged;
        UndoService.OnUndoPerformed += HandleHistoryPerformed;
        UndoService.OnRedoPerformed += HandleHistoryPerformed;
        _remoteBoardRefresh = Services.GetService(typeof(IRemoteBoardRefreshService)) as IRemoteBoardRefreshService;
        _remoteBoardRefresh?.RegisterForRemoteRefresh(HandleRemoteBoardRefreshedAsync);

        var queryDateApplied = ApplyQueryDate();
        var paintedFromCache = false;
        if (BoardData.TryGetCachedSnapshot(out var cached) && cached is not null)
        {
            ApplySnapshot(cached);
            _loading = false;
            paintedFromCache = true;
        }

        await Task.WhenAll(
            UserDay.InitializeAsync(),
            DateFormatService.InitializeAsync(),
            LoadPreferencesAsync());

        ApplyQueryDate();
        if (paintedFromCache)
        {
            if (!queryDateApplied)
            {
                _calInit = false;
            }

            // Re-apply with the resolved local day, week start, view state, and filter state.
            try
            {
                await RefreshAsync();
            }
            catch (Exception ex)
            {
                await HandleLoadErrorAsync(ex);
            }
        }
        else
        {
            await LoadAsync();
        }
    }

    private void HandleHistoryPerformed(object? sender, EventArgs e)
    {
        _ = InvokeAsync(RefreshAndRenderAsync);
    }

    private Task HandleRemoteBoardRefreshedAsync() => InvokeAsync(RefreshAndRenderAsync);

    private async Task RefreshAndRenderAsync()
    {
        try
        {
            await RefreshAsync();
            StateHasChanged();
        }
        catch
        {
            // Keep the current view if refresh fails.
        }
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
                    var changed = !_calInit || _selected != parsed || _visibleYear != parsed.Year || _visibleMonth != parsed.Month;
                    _selected = parsed;
                    _visibleYear = parsed.Year;
                    _visibleMonth = parsed.Month;
                    _calInit = true;
                    return changed;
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
        _cellCache = [];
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

    private void AddDailiesToCells(
        BoardSnapshot snapshot,
        HashSet<DateOnly> allDates,
        Dictionary<DateOnly, (List<DailyItem> Dailies, List<TodoItem> Todos)> byDate)
    {
        foreach (var item in snapshot.Dailies)
        {
            foreach (var date in allDates.Where(date => DailySchedule.IsScheduledOrPostponedOn(item, date)
                && (date != _today || !DailySchedule.IsSkippedOn(item, _today))))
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
        foreach (var (date, bucket) in byDate)
        {
            next[date] = (bucket.Dailies, bucket.Todos);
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
            await HandleLoadErrorAsync(ex);
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task HandleLoadErrorAsync(Exception ex)
    {
        _error = ex.Message;
        try
        {
            await Notifier.NotifyAsync(Loc.Stats["Couldn't load schedule. Try again."], Severity.Error);
        }
        catch (Exception)
        {
            // Best-effort toast. Fallback UI already indicates the failure.
        }
    }

    private async Task LoadPreferencesAsync()
    {
        await LoadPersistedViewStateAsync();
        try
        {
            var prefs = await PreferencesService.GetFastAsync();
            _weekStartDay = prefs.WeekStartDay;
        }
        catch (Exception ex)
        {
            LogBestEffort(ex, "Could not load the week start preference. Using Monday.");
            _weekStartDay = DayOfWeek.Monday;
        }
    }

    private void LogBestEffort(Exception ex, string message) =>
        (Services.GetService(typeof(ILogger<UpcomingPanel>)) as ILogger<UpcomingPanel>)?.LogDebug(ex, "{Message}", message);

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
        catch (Exception ex)
        {
            LogBestEffort(ex, "Could not load the saved upcoming view state.");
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
        catch (Exception ex)
        {
            // Ignored. The view does not persist.
            LogBestEffort(ex, "Could not save the upcoming view state.");
        }
    }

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
            UndoService.OnUndoPerformed -= HandleHistoryPerformed;
            UndoService.OnRedoPerformed -= HandleHistoryPerformed;
            _remoteBoardRefresh?.UnregisterForRemoteRefresh(HandleRemoteBoardRefreshedAsync);
            _swipeRef?.Dispose();
            _swipeRef = null;
        }
    }
}
