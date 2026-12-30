#pragma warning disable S8949, S6966, IDE0028, IDE0042, CA1859
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Js;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

using MudBlazor;

namespace App.Shared.RCL.Components;

public partial class BoardColumn : IAsyncDisposable
{
    [Inject] public required IBoardDataService BoardData { get; set; }
    [Inject] public required IDialogService DialogService { get; set; }
    [Inject] public required IUserNotifier Notifier { get; set; }
    [Inject] public required IUserTimeZoneService TimeZoneService { get; set; }
    [Inject] public required IUserDayService UserDay { get; set; }
    [Inject] public required IUndoService UndoService { get; set; }
    [Inject] public required IJSRuntime JS { get; set; }
    [Inject] public required IBoardColumnStateStore ColumnState { get; set; }
    [Inject] public required GlobalTimerService TimerService { get; set; }
    [Inject] public IUserPreferencesService? PreferencesService { get; set; }
    [Inject] public ILogger<BoardColumn>? Logger { get; set; }

    [Parameter][EditorRequired] public BoardSection Section { get; set; }

    [Parameter] public IReadOnlyList<BoardItem> Items { get; set; } = [];

    [Parameter] public EventCallback OnChanged { get; set; }

    [Parameter] public bool IsBoardFilterExcludingAll { get; set; }

    [Parameter] public string? SearchQuery { get; set; }

    [Parameter] public EventCallback OnClearBoardFilter { get; set; }

    /// <summary>Bulk selection replaces the add field and item actions with checkboxes.</summary>
    [Parameter] public bool SelectionMode { get; set; }

    [Parameter] public IReadOnlySet<Guid>? SelectedIds { get; set; }

    [Parameter] public EventCallback<BoardItem> OnToggleSelection { get; set; }

    /// <summary>
    ///     False while the phone shows another section. The column stays mounted so
    ///     switching back does not rebuild its cache, filter state, and Sortable list.
    /// </summary>
    [Parameter] public bool IsActive { get; set; } = true;

    private HabitListFilter _habitFilter;
    private DailyListFilter _dailyFilter = DailyListFilter.Due;
    private TodoListFilter _todoFilter = TodoListFilter.Active;
    private StreakDisplayMode _streakMode = StreakDisplayMode.Flexible;

    protected override bool ShouldRender() => IsActive;

    protected override async Task OnInitializedAsync()
    {
        await UserDay.InitializeAsync();
        UserDay.DayChanged += OnUserDayChanged;
        TimerService.StateChanged += OnTimerStateChanged;
        if (PreferencesService is not null)
        {
            PreferencesService.Changed += OnColumnPreferencesChanged;
            try
            {
                var prefs = await PreferencesService.GetAsync();
                _streakMode = prefs.StreakDisplayMode;
            }
            catch
            {
                // Keep default Flexible mode when preferences are unavailable.
            }
        }
        await LoadPersistedStateAsync();
    }

    private void OnColumnPreferencesChanged(object? sender, EventArgs e)
    {
        if (PreferencesService is null)
        {
            return;
        }

        _ = InvokeAsync(async () =>
        {
            try
            {
                var prefs = await PreferencesService.GetAsync();
                if (_streakMode == prefs.StreakDisplayMode)
                {
                    return;
                }

                _streakMode = prefs.StreakDisplayMode;
                StateHasChanged();
            }
            catch
            {
                // Ignore transient preference refresh errors.
            }
        });
    }

    private Guid? _lastFocusedItemId;

    private void OnTimerStateChanged()
    {
        var currentTargetId = TimerService.IsRunning ? TimerService.BoardItemId : null;
        if (currentTargetId == _lastFocusedItemId)
        {
            return;
        }

        var prevTargetId = _lastFocusedItemId;
        var affectsColumn = (currentTargetId is { } next && EffectiveItems.Any(i => i.Id == next))
            || (prevTargetId is { } prev && EffectiveItems.Any(i => i.Id == prev));
        _lastFocusedItemId = currentTargetId;
        if (!affectsColumn)
        {
            return;
        }

        _ = InvokeAsync(StateHasChanged);
    }

    private void OnUserDayChanged(object? sender, EventArgs e)
    {
        _ = InvokeAsync(() =>
        {
            RefreshLocalDay();
            _needRefresh = true;
            InvalidateVisibleCache();
            StateHasChanged();
        });
    }

    private async Task LoadPersistedStateAsync()
    {
        BoardColumnFilterState? state;
        try
        {
            state = await ColumnState.GetAsync();
        }
        catch (Exception ex)
        {
            Logger?.LogWarning(ex, "Loading persisted column filter state failed.");
            return;
        }

        if (state is null)
        {
            return;
        }

        if (Enum.TryParse<HabitListFilter>(state.HabitFilter, ignoreCase: true, out var habit))
        {
            _habitFilter = habit;
        }

        if (Enum.TryParse<DailyListFilter>(state.DailyFilter, ignoreCase: true, out var daily))
        {
            _dailyFilter = daily;
        }

        if (Enum.TryParse<TodoListFilter>(state.TodoFilter, ignoreCase: true, out var todo))
        {
            _todoFilter = todo;
        }
    }

    private async Task PersistStateAsync()
    {
        try
        {
            await ColumnState.SetAsync(new BoardColumnFilterState(
                _habitFilter.ToString(),
                _dailyFilter.ToString(),
                _todoFilter.ToString()));
        }
        catch (Exception ex)
        {
            Logger?.LogWarning(ex, "Saving column filter state failed.");
        }
    }

    private void SetHabitFilter(HabitListFilter filter)
    {
        _habitFilter = filter;
        OnFilterChanged();
    }

    private void SetDailyFilter(DailyListFilter filter)
    {
        _dailyFilter = filter;
        OnFilterChanged();
    }

    private void SetTodoFilter(TodoListFilter filter)
    {
        _todoFilter = filter;
        OnFilterChanged();
    }

    private void OnFilterChanged()
    {
        _needRefresh = true;
        InvalidateVisibleCache();
        _ = PersistStateAsync();
    }

    private bool IsColumnFilterHidingAll =>
        !IsBoardFilterExcludingAll && EffectiveItems.Any() && VisibleItems().Count == 0;

    private string GetColumnFilterName() =>
        GetColumnFilterChoices().First(choice => choice.IsActive).Label;

    private sealed record ColumnFilterChoice(string Label, bool IsActive, Action Select);

    private (BoardSection Section, int FilterKey)? _filterChoicesCacheKey;
    private IReadOnlyList<ColumnFilterChoice> _filterChoicesCache = [];

    private IReadOnlyList<ColumnFilterChoice> GetColumnFilterChoices()
    {
        var filterKey = Section switch
        {
            BoardSection.Habit => (int)_habitFilter,
            BoardSection.Daily => (int)_dailyFilter,
            _ => (int)_todoFilter
        };
        var key = (Section, filterKey);
        if (_filterChoicesCacheKey == key)
        {
            return _filterChoicesCache;
        }

        _filterChoicesCacheKey = key;
        _filterChoicesCache = Section switch
        {
            BoardSection.Habit =>
            [
                new(Loc.Board["All"], _habitFilter == HabitListFilter.All, () => SetHabitFilter(HabitListFilter.All)),
                new(Loc.Board["1-2 logs"], _habitFilter == HabitListFilter.Weak, () => SetHabitFilter(HabitListFilter.Weak)),
                new(Loc.Board["3+ logs"], _habitFilter == HabitListFilter.Strong, () => SetHabitFilter(HabitListFilter.Strong))
            ],
            BoardSection.Daily =>
            [
                new(Loc.Board["All"], _dailyFilter == DailyListFilter.All, () => SetDailyFilter(DailyListFilter.All)),
                new(Loc.Board["Due now"], _dailyFilter == DailyListFilter.Due, () => SetDailyFilter(DailyListFilter.Due)),
                new(Loc.Board["Later"], _dailyFilter == DailyListFilter.NotDue, () => SetDailyFilter(DailyListFilter.NotDue))
            ],
            _ =>
            [
                new(Loc.Board["Active"], _todoFilter == TodoListFilter.Active, () => SetTodoFilter(TodoListFilter.Active)),
                new(Loc.Board["Scheduled"], _todoFilter == TodoListFilter.Scheduled, () => SetTodoFilter(TodoListFilter.Scheduled)),
                new(Loc.Board["Done"], _todoFilter == TodoListFilter.Done, () => SetTodoFilter(TodoListFilter.Done))
            ]
        };
        return _filterChoicesCache;
    }

    private static ICollection<BoardItem> AsVirtualizeItems(IReadOnlyList<BoardItem> items) =>
        items as ICollection<BoardItem> ?? [.. items];

    private bool IsDefaultColumnFilter() => Section switch
    {
        BoardSection.Habit => _habitFilter == HabitListFilter.All,
        BoardSection.Daily => _dailyFilter == DailyListFilter.Due,
        _ => _todoFilter == TodoListFilter.Active
    };

    private string GetMobileColumnFilterButtonClass() =>
        IsDefaultColumnFilter()
            ? "board-mobile-filter-btn"
            : "board-mobile-filter-btn board-mobile-filter-btn--active";

    private string GetResetFilterLabel() => Section switch
    {
        BoardSection.Habit => Loc.Board["Show all habits"],
        BoardSection.Daily => Loc.Board["Show all dailies"],
        _ => Loc.Board["Show all to-dos"]
    };

    private string? GetFilterHint() => Section switch
    {
        BoardSection.Habit => _habitFilter switch
        {
            HabitListFilter.Weak => Loc.Board["Fewer than 3 logs in this period."],
            HabitListFilter.Strong => Loc.Board["3 or more logs in this period."],
            _ => null
        },
        BoardSection.Daily => _dailyFilter switch
        {
            DailyListFilter.NotDue => Loc.Board["Not due today."],
            _ => null
        },
        BoardSection.Todo => _todoFilter switch
        {
            TodoListFilter.Scheduled => Loc.Board["With a due date."],
            TodoListFilter.Done => Loc.Board["Done."],
            _ => null
        },
        _ => null
    };

    private void ResetColumnFilter()
    {
        switch (Section)
        {
            case BoardSection.Habit:
                SetHabitFilter(HabitListFilter.All);
                break;
            case BoardSection.Daily:
                SetDailyFilter(DailyListFilter.All);
                break;
            default:
                SetTodoFilter(TodoListFilter.Active);
                break;
        }
    }

    private enum HabitListFilter
    {
        All,
        Weak,
        Strong
    }

    private enum DailyListFilter
    {
        All,
        Due,
        NotDue
    }

    private enum TodoListFilter
    {
        Active,
        Scheduled,
        Done
    }

    private static string GetFilterBtnClass(bool active) =>
        active ? "board-filter-btn board-filter-btn--active" : "board-filter-btn";

    private string GetTitle() => GetSectionTitle(Section);

    internal static string GetSectionTitle(BoardSection section) => section switch
    {
        BoardSection.Habit => Loc.Board["Habits"],
        BoardSection.Daily => Loc.Board["Dailies"],
        BoardSection.Todo => Loc.Board["To-dos"],
        _ => Loc.Board["Board"]
    };

    private string GetAddPlaceholder()
    {
        return Section switch
        {
            BoardSection.Habit => Loc.Board["Add habit"],
            BoardSection.Daily => Loc.Board["Add daily"],
            BoardSection.Todo => Loc.Board["Add todo"],
            _ => Loc.Board["Add"]
        };
    }



    private string GetEmptyStateIcon()
    {
        return Section switch
        {
            BoardSection.Habit => Icons.Material.Outlined.Bolt,
            BoardSection.Daily => Icons.Material.Outlined.CalendarToday,
            BoardSection.Todo => Icons.Material.Outlined.PlaylistAddCheck,
            _ => Icons.Material.Outlined.Info
        };
    }

    private string GetEmptyStateTitle()
    {
        return Section switch
        {
            BoardSection.Habit => Loc.Board["No habits yet"],
            BoardSection.Daily => Loc.Board["No dailies yet"],
            BoardSection.Todo => Loc.Board["No to-dos yet"],
            _ => Loc.Board["No items here yet"]
        };
    }

    private string GetGlossaryText()
    {
        return Section switch
        {
            BoardSection.Habit => Loc.Board["Long-term goals. Log with + or -."],
            BoardSection.Daily => Loc.Board["Repeats on schedule. Check off each period."],
            BoardSection.Todo => Loc.Board["One-time tasks with due dates."],
            _ => string.Empty
        };
    }

    private string GetAccentClass() => GetSectionAccentClass(Section);

    internal static string GetSectionAccentClass(BoardSection section) => section switch
    {
        BoardSection.Habit => "board-column--habit",
        BoardSection.Daily => "board-column--daily",
        BoardSection.Todo => "board-column--todo",
        _ => string.Empty
    };

    public async ValueTask DisposeAsync()
    {
        UserDay.DayChanged -= OnUserDayChanged;
        if (PreferencesService is not null)
        {
            PreferencesService.Changed -= OnColumnPreferencesChanged;
        }
        TimerService.StateChanged -= OnTimerStateChanged;
        try
        {
            await BoardSortableJs.SafeDestroyAsync(JS, _columnInstanceId);
        }
        finally
        {
            _selfRef?.Dispose();
        }

        GC.SuppressFinalize(this);
    }

    private DateOnly _today;

    /// <summary>
    ///     One local-day read per parent render. Each <see cref="IUserDayService.Today" /> call
    ///     converts the clock to the user's timezone, and the card fragment read it twice per item.
    /// </summary>
    private DateOnly BoardToday() => _today;

    private void RefreshLocalDay() => _today = UserDay.Today;
}
