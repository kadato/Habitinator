#pragma warning disable S1144, IDE0051, IDE0052, CA1859 // Private members are referenced by the Razor markup part.
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

using MudBlazor;

namespace App.Shared.RCL.Components;

public partial class StatisticsPanel : IDisposable
{
    private readonly Dictionary<Guid, Dictionary<(int Row, int Col), ActivityHeatmapCellDto>> _dailyCellIndices = [];
    private readonly Dictionary<Guid, Dictionary<(int Row, int Col), ActivityHeatmapCellDto>> _habitCellIndices = [];

    private PersistingComponentStateSubscription _subscription;
    private ActivityDashboardDto? _data;
    private ActivityOverviewDto? _appliedOverview;
    private IReadOnlyList<DailyGraphPeriodOption>? _periodOptions;
    private Dictionary<(int R, int C), ActivityHeatmapCellDto> _cellIndex = [];
    private Func<DateOnly, bool>? _isTodayFunc;
    private Func<ActivityHeatmapCellDto, string>? _activityCellClassFunc;
    private Func<ActivityHeatmapCellDto, string?>? _activityCellTitleFunc;
    private Func<ActivityHeatmapCellDto, string>? _dailyCellClassFunc;
    private Func<ActivityHeatmapCellDto, string?>? _dailyCellTitleFunc;
    private Func<ActivityHeatmapCellDto, string>? _habitCellClassFunc;
    private Func<ActivityHeatmapCellDto, string?>? _habitCellTitleFunc;

    private int _weekBarMax;
    private bool _loading = true;
    private bool _periodBusy;
    private string? _error;

    private DailyContributionsViewDto? _dailyView;
    private HabitContributionsViewDto? _habitView;
    private string _selectedPeriodKey = DailyGraphPeriods.Rolling370Days;
    private string _tagFilter = "";
    private IReadOnlyCollection<string> _selectedTags = Array.Empty<string>();
    private bool _loadingDailies;
    private string? _dailyError;
    private bool _loadingHabits;
    private string? _habitError;
    private int _bestStreakDays;
    private string? _bestStreakTitle;
    private bool _shouldScrollToEnd;
    private DateOnly _heatmapToday;
    private bool _lastBoardOffline;

    private const int InitialVisibleConsistencyCount = 6;
    private const string OverviewStateKey = "stats_overview_data";
    private int _visibleConsistencyCount = InitialVisibleConsistencyCount;
    private bool _hideStatsNumbers;
    private IUserPreferencesService? _preferencesService;
    private int _loadVersion;
    private bool _disposed;
    private CancellationTokenSource? _loadCts;
    private readonly Dictionary<Guid, (string Label, string Tooltip)> _dailyRatioCache = [];

    [Inject] public ILogger<StatisticsPanel> Logger { get; set; } = default!;

    [Inject] public IOfflineStatisticsProvider OfflineStats { get; set; } = default!;

    [Inject] public App.Shared.RCL.Services.Board.Local.IBoardSyncRequestor SyncRequestor { get; set; } = default!;

    [Inject] private IServiceProvider Services { get; set; } = default!;

    private IUndoService? _undoService;

    private void LogFallback(Exception ex, string message) =>
        Logger.LogDebug(ex, "{Message}", message);

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_shouldScrollToEnd)
        {
            _shouldScrollToEnd = false;
            try
            {
                // Ensure the helper exists first. On cold load this render can win the race
                // against the page script loader, and a missed snap is never retried.
                // The loader dedupes, so this call is free once loaded.
                await JSRuntime.InvokeVoidAsync("habitinatorLoadScript", CancellationToken.None, "_content/App.Shared.RCL/js/statisticsScrolling.js");
                await JSRuntime.InvokeVoidAsync("scrollHeatmapsToEnd", CancellationToken.None);
            }
            catch (Exception)
            {
                // Ignore JS errors if components disappear or JS isn't ready
            }
        }
    }

    protected override async Task OnInitializedAsync()
    {
        _isTodayFunc = IsHeatmapToday;
        _activityCellClassFunc = ActivityHeatmapCellClass;
        _activityCellTitleFunc = c => HeatmapDayTitle(c.Date, c.Count);
        _dailyCellClassFunc = DailyHeatmapCellClass;
        _dailyCellTitleFunc = DailyHeatmapDayTitle;
        _habitCellClassFunc = HabitHeatmapCellClass;
        _habitCellTitleFunc = c => HabitHeatmapDayTitle(c.Date, c.Count);

        _subscription = ApplicationState.RegisterOnPersisting(PersistStatisticsData);
        await UserDay.InitializeAsync(CancellationToken.None);
        try
        {
            _lastBoardOffline = BoardSync.IsOffline;
            BoardSync.Changed += OnBoardSyncChanged;
        }
        catch
        {
            // Best effort. Banner updates on next render.
        }
        UserDay.DayChanged += OnUserDayChanged;
        _undoService = Services.GetService(typeof(IUndoService)) as IUndoService;
        if (_undoService is not null)
        {
            _undoService.OnUndoPerformed += HandleHistoryPerformed;
            _undoService.OnRedoPerformed += HandleHistoryPerformed;
        }
        _preferencesService = Services.GetService(typeof(IUserPreferencesService)) as IUserPreferencesService;
        if (_preferencesService is not null)
        {
            _preferencesService.Changed += OnStatsPreferencesChanged;
            try
            {
                var prefs = await _preferencesService.GetAsync(CancellationToken.None);
                _hideStatsNumbers = prefs.HideStatsNumbers;
            }
            catch
            {
                // Best effort.
            }
        }
        _heatmapToday = UserDay.Today;
        if (TryRestoreInitialOverview())
        {
            _loading = false;
        }

        try
        {
            await DateFormatService.InitializeAsync(CancellationToken.None);
            await LoadStatisticsAsync(_selectedPeriodKey);
        }
        catch (Exception ex)
        {
            await HandleInitErrorAsync(ex);
        }
        finally
        {
            _loadingDailies = false;
            _loadingHabits = false;
            _loading = false;
        }
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing)
        {
            return;
        }

        _disposed = true;
        _loadVersion++;
        try
        {
            _loadCts?.Cancel();
        }
        catch
        {
            // Best effort during disposal.
        }
        _loadCts?.Dispose();
        _loadCts = null;
        try
        {
            BoardSync.Changed -= OnBoardSyncChanged;
        }
        catch
        {
            // Best effort during disposal.
        }
        UserDay.DayChanged -= OnUserDayChanged;
        if (_undoService is not null)
        {
            _undoService.OnUndoPerformed -= HandleHistoryPerformed;
            _undoService.OnRedoPerformed -= HandleHistoryPerformed;
        }
        if (_preferencesService is not null)
        {
            _preferencesService.Changed -= OnStatsPreferencesChanged;
        }
        _subscription.Dispose();
    }

    private void HandleHistoryPerformed(object? sender, EventArgs e)
    {
        _ = InvokeAsync(async () =>
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                await RefreshAfterDialogAsync();
            }
            catch
            {
                // Keep the current view if refresh fails.
            }
        });
    }

    private void OnBoardSyncChanged(object? sender, EventArgs e)
    {
        // The panel reads only IsOffline. Every other sync tick would repaint thousands of
        // heatmap cells.
        var offline = BoardSync.IsOffline;
        if (offline == _lastBoardOffline)
        {
            return;
        }

        _lastBoardOffline = offline;
        _ = InvokeAsync(StateHasChanged);
    }

    private void OnUserDayChanged(object? sender, EventArgs e)
    {
        _ = InvokeAsync(async () =>
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                var today = UserDay.Today;
                if (_heatmapToday != default && today != _heatmapToday)
                {
                    Stats.InvalidateCache();
                    await LoadStatisticsAsync(_selectedPeriodKey);
                }

                StateHasChanged();
            }
            catch
            {
                // Keep the current view if refresh fails.
            }
        });
    }

    private void ApplyOverview(ActivityOverviewDto overview)
    {
        if (ReferenceEquals(_appliedOverview, overview))
        {
            return;
        }

        _appliedOverview = overview;
        _data = overview.Dashboard;
        _dailyView = overview.DailyContributions;
        _habitView = overview.HabitContributions;

        _selectedPeriodKey = _data.PeriodKey;
        PruneTagFilter(_data.AvailableTags);

        _periodOptions = _dailyView.PeriodOptions;
        _cellIndex = _data.Heatmap.ToDictionary(x => (x.DayRow, x.WeekCol));
        _dailyCellIndices.Clear();
        _habitCellIndices.Clear();
        _dailyRatioCache.Clear();
        _weekBarMax = _data.WeekBars.Count == 0
            ? 0
            : _data.WeekBars.Max(x => x.EventCount);
        _shouldScrollToEnd = true;
    }

    private void ApplyDashboard(ActivityDashboardDto dashboard)
    {
        _appliedOverview = null;
        _data = dashboard;
        _selectedPeriodKey = dashboard.PeriodKey;
        PruneTagFilter(dashboard.AvailableTags);

        _cellIndex = dashboard.Heatmap.ToDictionary(x => (x.DayRow, x.WeekCol));
        _weekBarMax = dashboard.WeekBars.Count == 0
            ? 0
            : dashboard.WeekBars.Max(x => x.EventCount);
        _shouldScrollToEnd = true;
    }

    private void ApplyDailyContributions(DailyContributionsViewDto dailyView)
    {
        _appliedOverview = null;
        _dailyView = dailyView;
        _periodOptions = dailyView.PeriodOptions;
        _selectedPeriodKey = dailyView.PeriodKey;
        _dailyCellIndices.Clear();
        _dailyRatioCache.Clear();
        // Fresh grids mount with this paint. Cold load renders skeletons first, so snap them too.
        _shouldScrollToEnd = true;
    }

    private void OnStatsPreferencesChanged(object? sender, EventArgs e)
    {
        if (_preferencesService is null)
        {
            return;
        }

        _ = InvokeAsync(async () =>
        {
            try
            {
                var prefs = await _preferencesService.GetAsync(CancellationToken.None);
                if (_hideStatsNumbers == prefs.HideStatsNumbers)
                {
                    return;
                }

                _hideStatsNumbers = prefs.HideStatsNumbers;
                StateHasChanged();
            }
            catch
            {
                // Best effort.
            }
        });
    }

    private void ApplyHabitContributions(HabitContributionsViewDto habitView)
    {
        _appliedOverview = null;
        _habitView = habitView;
        _periodOptions ??= habitView.PeriodOptions;
        _habitCellIndices.Clear();
        // Fresh grids mount with this paint. Cold load renders skeletons first, so snap them too.
        _shouldScrollToEnd = true;
    }
}
