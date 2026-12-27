#pragma warning disable MUD0012

using System.Text.RegularExpressions;

using App.Shared.RCL.Components;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Bunit;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using MudBlazor;
using MudBlazor.Services;

using NSubstitute;

namespace App.Shared.RCL.Tests;

public sealed partial class UpcomingPanelTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly IBoardDataService _boardData = Substitute.For<IBoardDataService>();
    private readonly IUserTimeZoneService _timeZone = Substitute.For<IUserTimeZoneService>();
    private readonly IUserDateFormatService _dateFormat = Substitute.For<IUserDateFormatService>();
    private readonly IUserNotifier _notifier = Substitute.For<IUserNotifier>();
    private readonly IUpcomingViewStateStore _viewState = Substitute.For<IUpcomingViewStateStore>();
    private readonly IUserPreferencesService _prefs = Substitute.For<IUserPreferencesService>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly IUndoService _undo = Substitute.For<IUndoService>();
    private readonly IRenderedComponent<MudPopoverProvider> _popoverProvider;

    public UpcomingPanelTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddSingleton(_boardData);
        _ctx.Services.AddSingleton(_timeZone);
        _ctx.Services.AddSingleton(_dateFormat);
        _ctx.Services.AddSingleton(_notifier);
        _ctx.Services.AddSingleton(_viewState);
        _ctx.Services.AddSingleton(_prefs);
        _ctx.Services.AddSingleton(_dialogs);
        _ctx.Services.AddSingleton(_undo);
        _ctx.Services.AddSingleton<TestUserDayService>();
        _ctx.Services.AddSingleton<IUserDayService>(sp => sp.GetRequiredService<TestUserDayService>());
        _popoverProvider = _ctx.Render<MudPopoverProvider>();
        _viewState.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<UpcomingViewState?>(null));
        _prefs.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(UserPreferences.CreateDefault()));
        _dateFormat.Format(Arg.Any<DateOnly>()).Returns(x => ((DateOnly)x[0]!).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public void Renders_Overdue_Today_And_Future_With_Schedule_Reasons()
    {
        var today = new DateOnly(2024, 1, 8); // Monday
        _ctx.Services.GetRequiredService<TestUserDayService>().Today = today;
        var overdue = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Late todo",
            TodoDueDate = today.AddDays(-2),
        };
        var daily = new DailyItem
        {
            Id = Guid.NewGuid(),
            Title = "Gym",
            DailyStartDate = new DateOnly(2024, 1, 1),
            DailyRepeat = DailyRepeatType.Weekly,
            DailyRepeatInterval = 1,
            DailyWeekdays = DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Wednesday),
        };
        var snapshot = new BoardSnapshot([], [daily], [overdue]);
        _boardData.GetSnapshotAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(snapshot));
        // Month grid shows neighbouring days (Tomorrow) and chip hints (Mon, Wed).
        _viewState.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<UpcomingViewState?>(new UpcomingViewState("Month", "All")));

        var cut = _ctx.Render<UpcomingPanel>();
        cut.WaitForState(() => cut.Markup.Contains("Gym"), TimeSpan.FromSeconds(5));

        cut.Markup.Should().Contain("Overdue");
        cut.Markup.Should().Contain("Late todo");
        cut.Markup.Should().Contain("Today");
        cut.Markup.Should().Contain("Tomorrow");
        cut.Markup.Should().Contain("Mon, Wed");
    }

    [Fact]
    public void Renders_Empty_State_When_Nothing_Scheduled()
    {
        _boardData.GetSnapshotAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BoardSnapshot([], [], [])));

        var cut = _ctx.Render<UpcomingPanel>();
        cut.WaitForState(() => cut.Markup.Contains("Nothing scheduled"), TimeSpan.FromSeconds(5));

        cut.Markup.Should().Contain("Today");
        cut.Markup.Should().NotContain("Overdue");
    }

    [Fact]
    public void Today_Toggle_Calls_BoardData()
    {
        var daily = new DailyItem
        {
            Id = Guid.NewGuid(),
            Title = "Read",
            DailyStartDate = new DateOnly(2024, 1, 1),
            DailyRepeat = DailyRepeatType.Daily,
            DailyRepeatInterval = 1,
        };
        var snapshot = new BoardSnapshot([], [daily], []);
        _boardData.GetSnapshotAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(snapshot));
        _boardData.ToggleItemAsync(BoardSection.Daily, daily.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(daily));

        var cut = _ctx.Render<UpcomingPanel>();
        cut.WaitForState(() => cut.Markup.Contains("Read"), TimeSpan.FromSeconds(5));

        var checkbox = cut.Find(".upcoming-check input");
        checkbox.Change(true);

        _boardData.Received(1).ToggleItemAsync(BoardSection.Daily, daily.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Today_Toggle_Updates_Optimistically_And_Reverts_On_Failure()
    {
        var daily = new DailyItem
        {
            Id = Guid.NewGuid(),
            Title = "Read",
            DailyStartDate = new DateOnly(2024, 1, 1),
            DailyRepeat = DailyRepeatType.Daily,
            DailyRepeatInterval = 1,
        };
        var snapshot = new BoardSnapshot([], [daily], []);
        var tcs = new TaskCompletionSource<BoardItem?>();
        _boardData.GetSnapshotAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(snapshot));
        _boardData.ToggleItemAsync(BoardSection.Daily, daily.Id, Arg.Any<CancellationToken>())
            .Returns(_ => tcs.Task);

        var cut = _ctx.Render<UpcomingPanel>();
        await cut.WaitForStateAsync(() => cut.Markup.Contains("Read"), TimeSpan.FromSeconds(5));

        var toggleTask = cut.InvokeAsync(() => cut.Find(".upcoming-check input").ChangeAsync(true));

        await cut.WaitForAssertionAsync(
            () => cut.Find(".upcoming-check input").HasAttribute("checked").Should().BeTrue(),
            TimeSpan.FromSeconds(5));

        tcs.SetException(new InvalidOperationException("network error"));
        await toggleTask;

        await cut.WaitForAssertionAsync(
            () => cut.Find(".upcoming-check input").HasAttribute("checked").Should().BeFalse(),
            TimeSpan.FromSeconds(5));
        await _notifier.Received(1).NotifyAsync(Arg.Any<string>(), Severity.Error, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Restores_Persisted_View_And_Filter()
    {
        _boardData.GetSnapshotAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BoardSnapshot([], [], [])));
        _viewState.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<UpcomingViewState?>(new UpcomingViewState("Week", "Dailies")));

        var cut = _ctx.Render<UpcomingPanel>();
        cut.WaitForState(() => cut.Markup.Contains("Nothing scheduled"), TimeSpan.FromSeconds(5));

        var weekBtn = cut.FindAll("button").Single(b => b.TextContent.Trim() == "Week");
        weekBtn.ClassList.Should().Contain("cal-seg__btn--active");
        var dailiesBtn = cut.FindAll("button").Single(b => b.TextContent.Contains("Dailies"));
        dailiesBtn.ClassList.Should().Contain("cal-seg__btn--active");
    }

    [Fact]
    public void Persists_View_And_Filter_On_Tab_Click()
    {
        _boardData.GetSnapshotAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BoardSnapshot([], [], [])));

        var cut = _ctx.Render<UpcomingPanel>();
        cut.WaitForState(() => cut.Markup.Contains("Nothing scheduled"), TimeSpan.FromSeconds(5));

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Week").Click();
        cut.WaitForAssertion(() =>
            _viewState.Received().SetAsync(
                Arg.Is<UpcomingViewState>(s => s.View == "Week"),
                Arg.Any<CancellationToken>()),
            TimeSpan.FromSeconds(5));

        cut.FindAll("button").Single(b => b.TextContent.Contains("Dailies")).Click();
        cut.WaitForAssertion(() =>
            _viewState.Received().SetAsync(
                Arg.Is<UpcomingViewState>(s => s.Filter == "Dailies"),
                Arg.Any<CancellationToken>()),
            TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Week_Selecting_Day_Keeps_Window_And_Moves_Agenda()
    {
        _boardData.GetSnapshotAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BoardSnapshot([], [], [])));
        _viewState.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<UpcomingViewState?>(new UpcomingViewState("Week", "All")));

        var cut = _ctx.Render<UpcomingPanel>();
        cut.WaitForState(() => cut.FindAll(".cal-week-grid button").Count == 7, TimeSpan.FromSeconds(5));
        var before = cut.FindAll(".cal-week-grid button")
            .Select(b => b.TextContent).ToList();

        // Tap the third visible day. The grid window must not move, only the agenda.
        cut.FindAll(".cal-week-grid button")[2].Click();

        var afterCells = cut.FindAll(".cal-week-grid button");
        afterCells.Select(b => b.TextContent).Should().BeEquivalentTo(before);
        afterCells[2].GetAttribute("aria-current").Should().Be("date");
    }

    [Fact]
    public void Month_Grid_Uses_Roving_Focus_And_Arrow_Keys_Update_The_Url()
    {
        _boardData.GetSnapshotAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BoardSnapshot([], [], [])));
        _viewState.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<UpcomingViewState?>(new UpcomingViewState("Month", "All")));
        var userDay = _ctx.Services.GetRequiredService<TestUserDayService>();
        userDay.Today = new DateOnly(2024, 1, 8);

        var cut = _ctx.Render<UpcomingPanel>();
        cut.WaitForState(() => cut.FindAll(".cal-grid--month button").Count == 42, TimeSpan.FromSeconds(5));

        var tabStops = cut.FindAll(".cal-grid--month button")
            .Where(b => b.GetAttribute("tabindex") == "0")
            .ToList();
        tabStops.Should().ContainSingle();
        tabStops[0].GetAttribute("data-cal-date").Should().Be("2024-01-08");

        tabStops[0].KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "ArrowRight" });

        cut.WaitForAssertion(() =>
        {
            var selected = cut.Find(".cal-grid--month button[data-cal-date='2024-01-09']");
            selected.GetAttribute("tabindex").Should().Be("0");
            selected.GetAttribute("aria-current").Should().Be("date");
        }, TimeSpan.FromSeconds(5));

        _ctx.Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>()
            .Uri.Should().EndWith("upcoming?date=2024-01-09");
    }

    [Fact]
    public void Week_Top_Nav_Moves_Window()
    {
        _boardData.GetSnapshotAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BoardSnapshot([], [], [])));
        _viewState.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<UpcomingViewState?>(new UpcomingViewState("Week", "All")));

        var cut = _ctx.Render<UpcomingPanel>();
        cut.WaitForState(() => cut.FindAll(".cal-week-grid button").Count == 7, TimeSpan.FromSeconds(5));
        var firstBefore = ExtractDate(cut.FindAll(".cal-week-grid button")[0].TextContent);

        cut.Find("button[aria-label='Next week']").Click();

        cut.WaitForAssertion(() =>
        {
            var firstAfter = ExtractDate(cut.FindAll(".cal-week-grid button")[0].TextContent);
            firstAfter.Should().Be(firstBefore.AddDays(7));
        }, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Retired_Next7_Maps_To_Week()
    {
        _boardData.GetSnapshotAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BoardSnapshot([], [], [])));
        _viewState.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<UpcomingViewState?>(new UpcomingViewState("Next7", "All")));

        var cut = _ctx.Render<UpcomingPanel>();
        cut.WaitForState(() => cut.Markup.Contains("Nothing scheduled"), TimeSpan.FromSeconds(5));

        var weekBtn = cut.FindAll("button").Single(b => b.TextContent.Trim() == "Week");
        weekBtn.ClassList.Should().Contain("cal-seg__btn--active");
    }

    private static DateOnly ExtractDate(string? text)
    {
        var match = DatePattern().Match(text ?? string.Empty);
        match.Success.Should().BeTrue("cell text should contain the formatted date");
        return DateOnly.Parse(match.Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}")]
    private static partial Regex DatePattern();

    [Fact]
    public void Ignores_Invalid_Persisted_Values()
    {
        _boardData.GetSnapshotAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BoardSnapshot([], [], [])));
        _viewState.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<UpcomingViewState?>(new UpcomingViewState("Nope", "Bogus")));

        var cut = _ctx.Render<UpcomingPanel>();
        cut.WaitForState(() => cut.Markup.Contains("Nothing scheduled"), TimeSpan.FromSeconds(5));

        // Defaults are Day and All.
        var dayBtn = cut.FindAll("button").Single(b => b.TextContent.Trim() == "Day");
        dayBtn.ClassList.Should().Contain("cal-seg__btn--active");
        var allBtn = cut.FindAll("button").Single(b => b.TextContent.Contains("All ("));
        allBtn.ClassList.Should().Contain("cal-seg__btn--active");
    }

    [Fact]
    public void Month_Grid_Forecasts_Future_Occurrences_Of_A_Repeating_Todo()
    {
        var today = new DateOnly(2024, 1, 8);
        _ctx.Services.GetRequiredService<TestUserDayService>().Today = today;
        var repeat = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Water plants",
            TodoDueDate = today,
            TodoRepeat = TodoRepeatType.Daily,
            TodoRepeatInterval = 2,
        };
        _boardData.GetSnapshotAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BoardSnapshot([], [], [repeat])));
        _viewState.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<UpcomingViewState?>(new UpcomingViewState("Month", "Todos")));

        var cut = _ctx.Render<UpcomingPanel>();
        cut.WaitForState(() => cut.FindAll(".cal-grid--month button").Count == 42, TimeSpan.FromSeconds(5));

        MonthCell(cut, today).TextContent.Should().Contain("Water plants");
        MonthCell(cut, today.AddDays(1)).TextContent.Should().NotContain("Water plants");
        MonthCell(cut, today.AddDays(2)).TextContent.Should().Contain("Water plants");
        MonthCell(cut, today.AddDays(4)).TextContent.Should().Contain("Water plants");
    }

    [Fact]
    public void Completed_Repeat_Appears_On_Its_Next_Occurrence()
    {
        var today = new DateOnly(2024, 1, 8);
        _ctx.Services.GetRequiredService<TestUserDayService>().Today = today;
        var repeat = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Water plants",
            TodoDueDate = today,
            IsCompleted = true,
            TodoRepeat = TodoRepeatType.Daily,
            TodoRepeatInterval = 1,
            TodoLastCompletedOn = today,
        };
        _boardData.GetSnapshotAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BoardSnapshot([], [], [repeat])));
        _viewState.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<UpcomingViewState?>(new UpcomingViewState("Month", "Todos")));

        var cut = _ctx.Render<UpcomingPanel>();
        cut.WaitForState(() => cut.FindAll(".cal-grid--month button").Count == 42, TimeSpan.FromSeconds(5));

        MonthCell(cut, today).TextContent.Should().NotContain("Water plants");
        MonthCell(cut, today.AddDays(1)).TextContent.Should().Contain("Water plants");
    }

    [Fact]
    public void Future_Occurrence_Lists_The_Repeat_And_Hides_Completion()
    {
        var today = new DateOnly(2024, 1, 8);
        _ctx.Services.GetRequiredService<TestUserDayService>().Today = today;
        var repeat = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Water plants",
            TodoDueDate = today,
            TodoRepeat = TodoRepeatType.Daily,
            TodoRepeatInterval = 1,
        };
        _boardData.GetSnapshotAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BoardSnapshot([], [], [repeat])));
        _viewState.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<UpcomingViewState?>(new UpcomingViewState("Month", "Todos")));

        var cut = _ctx.Render<UpcomingPanel>();
        cut.WaitForState(() => cut.FindAll(".cal-grid--month button").Count == 42, TimeSpan.FromSeconds(5));

        MonthCell(cut, today.AddDays(2)).Click();

        cut.WaitForAssertion(() =>
        {
            var agenda = cut.Find("#upcoming-day-2024-01-10");
            agenda.TextContent.Should().Contain("Water plants");
            agenda.TextContent.Should().Contain("Repeats daily");
            agenda.QuerySelectorAll("button[aria-label='Mark Water plants complete']").Should().BeEmpty();
        }, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task MoveOverdueToToday_Updates_Optimistically_And_Rolls_Back_On_Error()
    {
        var today = new DateOnly(2024, 1, 8);
        _ctx.Services.GetRequiredService<TestUserDayService>().Today = today;
        var first = new TodoItem { Id = Guid.NewGuid(), Title = "Pay rent", TodoDueDate = today.AddDays(-2) };
        var second = new TodoItem { Id = Guid.NewGuid(), Title = "Email team", TodoDueDate = today.AddDays(-1) };
        _boardData.GetSnapshotAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BoardSnapshot([], [], [first, second])));
        var tcs = new TaskCompletionSource<IReadOnlyList<BoardItem>>();
        _boardData.BulkUpdateTodoDueDatesAsync(Arg.Any<IReadOnlyList<TodoItem>>(), Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .Returns(_ => tcs.Task);

        var cut = _ctx.Render<UpcomingPanel>();
        await cut.WaitForStateAsync(() => cut.FindAll("#upcoming-overdue .cal-row").Count == 2, TimeSpan.FromSeconds(5));

        var moveTask = cut.Find("#upcoming-overdue .cal-card__head button").ClickAsync();

        await cut.WaitForAssertionAsync(() =>
        {
            cut.FindAll("#upcoming-overdue").Should().BeEmpty();
            cut.Find("#upcoming-day-2024-01-08").TextContent.Should().Contain("Pay rent");
            cut.Find("#upcoming-day-2024-01-08").TextContent.Should().Contain("Email team");
        }, TimeSpan.FromSeconds(5));

        tcs.SetException(new InvalidOperationException("network error"));
        await moveTask;

        await cut.WaitForAssertionAsync(() =>
        {
            cut.FindAll("#upcoming-overdue .cal-row").Should().HaveCount(2);
        }, TimeSpan.FromSeconds(5));
        await _notifier.Received(1).NotifyAsync(Arg.Any<string>(), Severity.Error, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Overdue_Row_Menu_Lazy_Mounts_Items_On_Open()
    {
        var today = new DateOnly(2024, 1, 8);
        _ctx.Services.GetRequiredService<TestUserDayService>().Today = today;
        var overdue = new TodoItem { Id = Guid.NewGuid(), Title = "Renew card", TodoDueDate = today.AddDays(-1) };
        _boardData.GetSnapshotAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BoardSnapshot([], [], [overdue])));

        var cut = _ctx.Render<UpcomingPanel>();
        await cut.WaitForStateAsync(() => cut.FindAll("#upcoming-overdue .cal-row").Count == 1, TimeSpan.FromSeconds(5));

        _popoverProvider.Markup.Should().NotContain("Defer by one day");

        await cut.Find("#upcoming-overdue .cal-menu-trigger").ClickAsync();

        await _popoverProvider.WaitForAssertionAsync(
            () => _popoverProvider.Markup.Should().Contain("Defer by one day"),
            TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Refreshes_When_Undo_Or_Redo_Is_Performed()
    {
        var today = new DateOnly(2024, 1, 8);
        _ctx.Services.GetRequiredService<TestUserDayService>().Today = today;
        var todo = new TodoItem { Id = Guid.NewGuid(), Title = "Initial todo", TodoDueDate = today };
        var undoneTodo = todo with { Title = "Restored todo" };
        var redoneTodo = todo with { Title = "Redone todo" };

        _boardData.GetSnapshotAsync(Arg.Any<CancellationToken>())
            .Returns(
                Task.FromResult(new BoardSnapshot([], [], [todo])),
                Task.FromResult(new BoardSnapshot([], [], [undoneTodo])),
                Task.FromResult(new BoardSnapshot([], [], [redoneTodo])));

        var cut = _ctx.Render<UpcomingPanel>();
        await cut.WaitForAssertionAsync(() => cut.Markup.Should().Contain("Initial todo"), TimeSpan.FromSeconds(5));

        _undo.OnUndoPerformed += Raise.Event();
        await cut.WaitForAssertionAsync(() => cut.Markup.Should().Contain("Restored todo"), TimeSpan.FromSeconds(5));

        _undo.OnRedoPerformed += Raise.Event();
        await cut.WaitForAssertionAsync(() => cut.Markup.Should().Contain("Redone todo"), TimeSpan.FromSeconds(5));
    }

    private static AngleSharp.Dom.IElement MonthCell(IRenderedComponent<UpcomingPanel> cut, DateOnly date) =>
        cut.Find($".cal-grid--month button[data-cal-date='{date:yyyy-MM-dd}']");
}
