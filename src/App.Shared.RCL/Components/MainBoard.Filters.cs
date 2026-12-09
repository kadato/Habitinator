#pragma warning disable S4487, S2325, S3459, S8949, S6966 // Razor markup reads and assigns the flagged fields through @if bindings and @ref. The flagged methods call injected services and ComponentBase members. Sonar analyzes this code-behind file in isolation.
using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

using MudBlazor;

namespace App.Shared.RCL.Components;

public partial class MainBoard
{
    private IReadOnlyList<HabitItem> _filteredHabits = [];
    private IReadOnlyList<DailyItem> _filteredDailies = [];
    private IReadOnlyList<TodoItem> _filteredTodos = [];
    private string _searchText = string.Empty;
    private string _appliedSearchText = string.Empty;
    private readonly HashSet<string> _selectedFilterTags = [];
    private bool _requireAllFilterTags;
    private BoardQuickFilter _quickFilter = BoardQuickFilter.All;
    private int _mobileSectionIndex;
    private readonly HashSet<int> _mountedMobileSections = [];
    private ColumnSpec[] _cachedBoardColumns = [];
    private List<string> _cachedTagMenu = [];
    private IReadOnlyList<HabitItem>? _lastTagMenuHabits;
    private IReadOnlyList<DailyItem>? _lastTagMenuDailies;
    private IReadOnlyList<TodoItem>? _lastTagMenuTodos;
    private IReadOnlyList<HabitItem>? _lastFilteredHabitsSource;
    private IReadOnlyList<DailyItem>? _lastFilteredDailiesSource;
    private IReadOnlyList<TodoItem>? _lastFilteredTodosSource;
    private string? _lastFilterSignature;
    private DateOnly _lastFilterDay;
    private string _cachedTagsTriggerTitle = Loc.Board["Filter by tags"];
    private int _cachedDailiesDueOpenCount;
    private int _cachedOpenTodoCount;
    private CancellationTokenSource? _searchDebounceCts;
    private MudMenu? _tagsMenu;

    private IReadOnlyList<HabitItem> FilteredHabits => _filteredHabits;
    private IReadOnlyList<DailyItem> FilteredDailies => _filteredDailies;

    private int DailiesDueOpenCount => _cachedDailiesDueOpenCount;

    private IReadOnlyList<TodoItem> FilteredTodos => _filteredTodos;

    private int OpenTodoCount => _cachedOpenTodoCount;

    private sealed record ColumnSpec(BoardSection Section, IReadOnlyList<BoardItem> Items, bool IsExcluded);

    private ColumnSpec[] BoardColumns => _cachedBoardColumns;

    private bool IsFilteredOut(BoardSection section) => section switch
    {
        BoardSection.Habit => Habits.Count > 0 && FilteredHabits.Count == 0,
        BoardSection.Daily => Dailies.Count > 0 && FilteredDailies.Count == 0,
        _ => Todos.Count > 0 && FilteredTodos.Count == 0
    };

    private string GetSectionSwitcherClass(int index) =>
        index == _mobileSectionIndex
            ? "board-section-switcher__btn board-section-switcher__btn--active"
            : "board-section-switcher__btn";

    private string? GetSsrMobileSlotClass(int sectionIndex)
    {
        if (_isMobileViewport is not null)
        {
            return null;
        }

        return sectionIndex == _mobileSectionIndex
            ? "board-col-slot--mobile-active"
            : "board-col-slot--mobile-hidden";
    }

    private string GetTagsTriggerClass() =>
        SelectedFilterTagCount > 0
            ? "board-trigger-btn board-trigger-btn--active"
            : "board-trigger-btn";

    private string GetTagsTriggerTitle() => _cachedTagsTriggerTitle;

    private Origin TagsMenuAnchor => _isPhoneViewport == true ? Origin.TopRight : Origin.BottomRight;

    private Origin TagsMenuTransform => _isPhoneViewport == true ? Origin.BottomRight : Origin.TopRight;

    private async Task OnMobileSectionKeyDownAsync(KeyboardEventArgs e)
    {
        if (e.Key is not ("ArrowLeft" or "ArrowRight" or "Home" or "End"))
        {
            return;
        }

        var next = e.Key switch
        {
            "ArrowLeft" => (_mobileSectionIndex + 2) % 3,
            "ArrowRight" => (_mobileSectionIndex + 1) % 3,
            "Home" => 0,
            _ => 2
        };
        SetMobileSectionIndex(next);

        // The roving tabindex moves with the selection, so focus has to follow it.
        // Without this the user stays on the old tab and the next Tab press skips the strip.
        var target = next switch
        {
            0 => _sectionTab0Ref,
            1 => _sectionTab1Ref,
            _ => _sectionTab2Ref
        };
        await target.FocusAsync();
    }

    private void SetMobileSectionIndex(int index)
    {
        _mobileSectionIndex = index;
        UiSessionState.MobileSectionIndex = index;
        UiSessionState.MobileSectionChosen = true;
    }

    /// <summary>
    ///     On the first visit, put the phone on the section with work waiting. A manual
    ///     section choice lasts for the rest of the session.
    /// </summary>
    private void ApplyDefaultMobileSection()
    {
        if (UiSessionState.MobileSectionChosen)
        {
            return;
        }

        var today = UserDay.Today;
        var dueDailies = Dailies.Any(d =>
            !d.IsCompleted
            && (DailySchedule.IsDueOnDate(d, today) || DailyRollover.GetOldestMiss(d, today, TimeZoneService) is not null));
        var dueTodos = Todos.Any(t => !t.IsCompleted && t.TodoDueDate is { } due && due <= today);
        var index = 0;
        if (dueDailies)
        {
            index = 1;
        }
        else if (dueTodos)
        {
            index = 2;
        }

        _mobileSectionIndex = index;
        UiSessionState.MobileSectionIndex = index;
    }

    private void SetRequireAllFilterTags(bool value)
    {
        _requireAllFilterTags = value;
        UiSessionState.RequireAllFilterTags = value;
        RecomputeFilters();
    }

    private string GetTagMatchButtonClass(bool requireAll) =>
        requireAll == _requireAllFilterTags
            ? "board-tag-match__btn board-tag-match__btn--active"
            : "board-tag-match__btn";

    private void SetQuickFilter(BoardQuickFilter filter)
    {
        _quickFilter = filter;
        UiSessionState.QuickFilter = filter;
        RecomputeFilters();
    }

    private string GetQuickFilterClass(BoardQuickFilter filter) =>
        filter == _quickFilter
            ? "board-quick-filter board-quick-filter--active"
            : "board-quick-filter";

    private static string GetQuickFilterLabel(BoardQuickFilter filter) => filter switch
    {
        BoardQuickFilter.DueNow => Loc.Board["Due now"],
        BoardQuickFilter.Overdue => Loc.Board["Overdue"],
        BoardQuickFilter.ThisWeek => Loc.Board["This week"],
        BoardQuickFilter.HighPriority => Loc.Board["Priority"],
        _ => Loc.Board["All"]
    };

    private static string GetQuickFilterTitle(BoardQuickFilter filter) => filter switch
    {
        BoardQuickFilter.HighPriority => Loc.Board["Show only high and urgent items"],
        _ => GetQuickFilterLabel(filter)
    };

    private static readonly BoardQuickFilter[] QuickFilterOptions =
    [
        BoardQuickFilter.All,
        BoardQuickFilter.DueNow,
        BoardQuickFilter.Overdue,
        BoardQuickFilter.ThisWeek,
        BoardQuickFilter.HighPriority
    ];

    // The day strip is read several times per render. Each getter used to scan
    // every daily and to-do, and the overdue getter ran the rollover math for
    // each daily. Count them once when the rows or filters change.
    private int _todayDailyScheduled;
    private int _todayDailyDone;
    private int _todayTodoTotal;
    private int _todayTodoDone;
    private int _todayOverdueCount;

    private int TodayDailyScheduled => _todayDailyScheduled;

    private int TodayDailyDone => _todayDailyDone;

    private int TodayTodoTotal => _todayTodoTotal;

    private int TodayTodoDone => _todayTodoDone;

    private int TodayOverdueCount => _todayOverdueCount;

    private int TodayDailyPct =>
        TodayDailyScheduled == 0 ? 100 : (int)Math.Round(100.0 * TodayDailyDone / TodayDailyScheduled);

    private int TodayTodoPct =>
        TodayTodoTotal == 0 ? 100 : (int)Math.Round(100.0 * TodayTodoDone / TodayTodoTotal);

    private string TodayDailyScale =>
        (TodayDailyPct / 100.0).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    private string TodayTodoScale =>
        (TodayTodoPct / 100.0).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    private bool HasTodayWork => _todayDailyScheduled > 0 || _todayTodoTotal > 0 || _todayOverdueCount > 0;

    private List<string> GetAllTagNamesForMenu() => _cachedTagMenu;

    private int SelectedFilterTagCount => _selectedFilterTags.Count;

    private bool RequireAllFilterTags => _requireAllFilterTags;

    private BoardQuickFilter QuickFilter => _quickFilter;

    private void RecomputeFilters()
    {
        _appliedSearchText = _searchText;
        var today = UserDay.Today;
        if (_quickFilter == BoardQuickFilter.All
            && _selectedFilterTags.Count == 0
            && string.IsNullOrWhiteSpace(_searchText))
        {
            // No filter is active. Reuse the source lists so a mutation in one
            // section keeps the other columns' item references and skips their
            // cache rebuild.
            _filteredHabits = Habits;
            _filteredDailies = Dailies;
            _filteredTodos = Todos;
            _lastFilteredHabitsSource = null;
            _lastFilteredDailiesSource = null;
            _lastFilteredTodosSource = null;
            _lastFilterSignature = null;
        }
        else
        {
            var filterSignature = $"{(int)_quickFilter}|{_requireAllFilterTags}|{_searchText.Trim()}|{string.Join('\u001f', _selectedFilterTags.OrderBy(t => t, StringComparer.OrdinalIgnoreCase))}";
            var filterCriteriaChanged = !string.Equals(filterSignature, _lastFilterSignature, StringComparison.Ordinal)
                || _lastFilterDay != today;
            if (filterCriteriaChanged || !ReferenceEquals(_lastFilteredHabitsSource, Habits))
            {
                _filteredHabits = FilterItems(Habits, BoardSection.Habit);
                _lastFilteredHabitsSource = Habits;
            }
            if (filterCriteriaChanged || !ReferenceEquals(_lastFilteredDailiesSource, Dailies))
            {
                _filteredDailies = FilterItems(Dailies, BoardSection.Daily);
                _lastFilteredDailiesSource = Dailies;
            }
            if (filterCriteriaChanged || !ReferenceEquals(_lastFilteredTodosSource, Todos))
            {
                _filteredTodos = FilterItems(Todos, BoardSection.Todo);
                _lastFilteredTodosSource = Todos;
            }
            _lastFilterSignature = filterSignature;
            _lastFilterDay = today;
        }

        _cachedDailiesDueOpenCount = _filteredDailies.Count(d => DailySchedule.IsDueOnDate(d, today));
        _cachedOpenTodoCount = _filteredTodos.Count(t => !t.IsCompleted);
        _todayDailyScheduled = Dailies.Count(d =>
            DailySchedule.IsScheduledOrPostponedOn(d, today) && !DailySchedule.IsSkippedOn(d, today));
        _todayDailyDone = Dailies.Count(d =>
            DailySchedule.IsScheduledOrPostponedOn(d, today) && DailySchedule.IsCompleteForDate(d, today));
        _todayTodoTotal = Todos.Count(t => t.TodoDueDate == today);
        _todayTodoDone = Todos.Count(t => t.TodoDueDate == today && t.IsCompleted);
        _todayOverdueCount =
            Dailies.Count(d => !d.IsCompleted && DailyRollover.GetOldestMiss(d, today, TimeZoneService) is not null)
            + Todos.Count(t => !t.IsCompleted && t.TodoDueDate is { } due && due < today);
        if (!ReferenceEquals(_lastTagMenuHabits, Habits)
            || !ReferenceEquals(_lastTagMenuDailies, Dailies)
            || !ReferenceEquals(_lastTagMenuTodos, Todos))
        {
            _lastTagMenuHabits = Habits;
            _lastTagMenuDailies = Dailies;
            _lastTagMenuTodos = Todos;
            _cachedTagMenu = Habits.Cast<BoardItem>().Concat(Dailies).Concat(Todos)
                .SelectMany(i => BoardTagUtil.ParseTags(i.Tags))
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
                .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        _cachedTagsTriggerTitle = SelectedFilterTagCount == 0
            ? Loc.Board["Filter by tags"]
            : Loc.Board["Tags: {0}", string.Join(", ", _selectedFilterTags.OrderBy(t => t, StringComparer.OrdinalIgnoreCase))];
        _cachedBoardColumns =
        [
            new ColumnSpec(BoardSection.Habit, _filteredHabits, IsFilteredOut(BoardSection.Habit)),
            new ColumnSpec(BoardSection.Daily, _filteredDailies, IsFilteredOut(BoardSection.Daily)),
            new ColumnSpec(BoardSection.Todo, _filteredTodos, IsFilteredOut(BoardSection.Todo))
        ];
    }

    private List<TItem> FilterItems<TItem>(IReadOnlyList<TItem> source, BoardSection section)
        where TItem : BoardItem
    {
        var today = UserDay.Today;
        return source
            .Where(item => BoardQuickFilterRules.Matches(section, item, _quickFilter, today, TimeZoneService))
            .Where(MatchesGlobalFilters)
            .ToList();
    }

    private bool MatchesGlobalFilters(BoardItem item)
    {
        return MatchesTagFilter(item) && MatchesSearchQuery(item);
    }

    private bool MatchesTagFilter(BoardItem item)
    {
        if (_selectedFilterTags.Count == 0)
        {
            return true;
        }

        var itemTags = BoardTagUtil.ParseTags(item.Tags).ToList();
        return _requireAllFilterTags
            ? _selectedFilterTags.All(tag => itemTags.Contains(tag, StringComparer.OrdinalIgnoreCase))
            : itemTags.Any(_selectedFilterTags.Contains);
    }

    private bool MatchesSearchQuery(BoardItem item)
    {
        var q = _searchText.Trim();
        if (q.Length == 0)
        {
            return true;
        }

        if (item.Title.Contains(q, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (item.Notes is not null && item.Notes.Contains(q, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(item.ChecklistJson)
            && item.ChecklistJson.Contains(q, StringComparison.OrdinalIgnoreCase)
            && DailyChecklistJson.Parse(item.ChecklistJson).Any(line => line.Text.Contains(q, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (BoardTagUtil.ParseTags(item.Tags).Any(tag => tag.Contains(q, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    private bool IsFilterTagSelected(string tag)
    {
        return _selectedFilterTags.Contains(tag);
    }

    private void OnFilterTagChanged(string tag, bool isChecked)
    {
        if (isChecked)
        {
            _selectedFilterTags.Add(tag);
        }
        else
        {
            _ = _selectedFilterTags.Remove(tag);
        }

        UiSessionState.SelectedFilterTags.Clear();
        foreach (var t in _selectedFilterTags)
        {
            UiSessionState.SelectedFilterTags.Add(t);
        }

        RecomputeFilters();
    }

    private void PruneStaleFilterTags()
    {
        if (_selectedFilterTags.Count == 0)
        {
            return;
        }

        var available = new HashSet<string>(GetAllTagNamesForMenu(), StringComparer.OrdinalIgnoreCase);
        _selectedFilterTags.RemoveWhere(f => !available.Contains(f));
    }

    private void ClearBoardFilters()
    {
        _searchText = string.Empty;
        _selectedFilterTags.Clear();
        _quickFilter = BoardQuickFilter.All;
        UiSessionState.SearchText = string.Empty;
        UiSessionState.SelectedFilterTags.Clear();
        UiSessionState.QuickFilter = BoardQuickFilter.All;
        RecomputeFilters();
    }

    private void OnSearchTextChanged()
    {
        UiSessionState.SearchText = _searchText;
        try
        {
            _searchDebounceCts?.Cancel();
        }
        catch
        {
            // A canceled debounce is expected on rapid typing.
        }
        _searchDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _searchDebounceCts = cts;
        _ = DebouncedRecomputeAsync(cts);
    }

    private async Task DebouncedRecomputeAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(180, cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }
            RecomputeFilters();
            await InvokeAsync(StateHasChanged);
        }
        catch (OperationCanceledException)
        {
            // A newer keystroke won. Ignore.
        }
        finally
        {
            if (ReferenceEquals(_searchDebounceCts, cts))
            {
                _searchDebounceCts = null;
            }
            cts.Dispose();
        }
    }
}
