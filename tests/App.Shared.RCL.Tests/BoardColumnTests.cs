#pragma warning disable MUD0012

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

public sealed class BoardColumnTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly IBoardDataService _boardData = Substitute.For<IBoardDataService>();
    private readonly IDialogService _dialogService = Substitute.For<IDialogService>();
    private readonly IUserNotifier _notifier = Substitute.For<IUserNotifier>();
    private readonly IUserTimeZoneService _timeZone = Substitute.For<IUserTimeZoneService>();
    private readonly IUserDateFormatService _dateFormat = Substitute.For<IUserDateFormatService>();
    private readonly IUndoService _undoService = Substitute.For<IUndoService>();
    private readonly IBoardColumnStateStore _columnState = Substitute.For<IBoardColumnStateStore>();
    private readonly IUserPreferencesService _preferences = Substitute.For<IUserPreferencesService>();

    public BoardColumnTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddSingleton(_boardData);
        _ctx.Services.AddSingleton(_dialogService);
        _ctx.Services.AddSingleton(_notifier);
        _ctx.Services.AddSingleton(_timeZone);
        _ctx.Services.AddSingleton(_dateFormat);
        _ctx.Services.AddSingleton(_undoService);
        _ctx.Services.AddSingleton(_columnState);
        _ctx.Services.AddSingleton(_preferences);
        _ctx.Services.AddSingleton(new GlobalTimerService(new SystemClock()));
        _ctx.Services.AddSingleton<TestUserDayService>();
        _ctx.Services.AddSingleton<IUserDayService>(sp => sp.GetRequiredService<TestUserDayService>());

        _columnState.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardColumnFilterState?>(null));
        _preferences.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(UserPreferences.CreateDefault()));

        _dateFormat.Format(Arg.Any<DateOnly>())
            .Returns(x => ((DateOnly)x[0]!).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));

        _ = _ctx.Render<MudPopoverProvider>();
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public void Inactive_column_skips_renders_until_reactivated()
    {
        var cut = _ctx.Render<BoardColumn>(parameters => parameters
            .Add(p => p.Section, BoardSection.Todo)
            .Add(p => p.Items, Array.Empty<BoardItem>())
            .Add(p => p.IsActive, true));

        _ = cut.Find(".board-column");
        var renders = cut.RenderCount;

        cut.Render(parameters => parameters.Add(p => p.IsActive, false));
        cut.RenderCount.Should().Be(renders, "a hidden phone section must not re-render");

        cut.Render(parameters => parameters.Add(p => p.IsActive, true));
        cut.RenderCount.Should().BeGreaterThan(renders, "the column renders again when it is shown");
    }

    [Fact]
    public async Task Adding_a_todo_applies_the_inline_tag_and_due_date()
    {
        var created = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Buy milk",
        };
        _boardData.CreateItemAsync(BoardSection.Todo, "Buy milk", Arg.Any<Guid?>(), Arg.Any<CancellationToken>())
            .Returns(created);
        var cut = _ctx.Render<BoardColumn>(parameters => parameters
            .Add(p => p.Section, BoardSection.Todo)
            .Add(p => p.Items, []));

        await cut.Find(".board-add-field input").InputAsync("Buy milk #home due:tomorrow");
        await cut.Find("button[aria-label='Add todo']").ClickAsync();

        var expectedDue = _ctx.Services.GetRequiredService<TestUserDayService>().Today.AddDays(1);
        await _boardData.Received(1).CreateItemAsync(
            BoardSection.Todo,
            "Buy milk",
            Arg.Any<Guid?>(),
            Arg.Any<CancellationToken>());
        await _boardData.Received(1).UpdateTodoAsync(
            created.Id,
            Arg.Is<UpdateTodoArgs>(args => args.Tags == "home" && args.DueDate == expectedDue),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Updates_Visible_Items_When_Item_Title_Changes_Without_Count_Change()
    {
        var item = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Original Habit Title",
        };
        var cut = _ctx.Render<BoardColumn>(parameters => parameters
            .Add(p => p.Section, BoardSection.Habit)
            .Add(p => p.Items, [item]));

        cut.Markup.Should().Contain("Original Habit Title");

        var updatedItem = item with { Title = "Updated Habit Title" };
        cut.Render(parameters => parameters
            .Add(p => p.Items, [updatedItem]));

        cut.Markup.Should().NotContain("Original Habit Title");
        cut.Markup.Should().Contain("Updated Habit Title");
    }

    [Fact]
    public void Updates_Visible_Items_When_Todo_Completed_State_Changes()
    {
        var todo = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "My Todo",
            IsCompleted = false,
        };
        var cut = _ctx.Render<BoardColumn>(parameters => parameters
            .Add(p => p.Section, BoardSection.Todo)
            .Add(p => p.Items, [todo]));

        cut.Markup.Should().Contain("My Todo");

        // When marked completed, it should be filtered out from the default "Active" filter
        var completedTodo = todo with { IsCompleted = true };
        cut.Render(parameters => parameters
            .Add(p => p.Items, [completedTodo]));

        cut.Markup.Should().NotContain("board-row--done");
        cut.Markup.Should().Contain("\"Active\" hides 1.");
    }

    [Fact]
    public void Delayed_Daily_With_An_Overdue_Miss_Leaves_The_Due_Filter()
    {
        var userDay = _ctx.Services.GetRequiredService<TestUserDayService>();
        userDay.Today = new DateOnly(2026, 8, 12);
        var daily = new DailyItem
        {
            Id = Guid.NewGuid(),
            Title = "Gym",
            DailyStartDate = userDay.Today.AddDays(-10),
            DailyLastCompletedOn = userDay.Today.AddDays(-2),
            DailyPostponedUntil = userDay.Today.AddDays(1),
        };

        var cut = _ctx.Render<BoardColumn>(parameters => parameters
            .Add(p => p.Section, BoardSection.Daily)
            .Add(p => p.Items, [daily]));

        cut.Markup.Should().NotContain("Gym");

        var later = cut.FindAll("button").First(b => b.TextContent.Trim() == "Later");
        later.Click();

        cut.Markup.Should().Contain("Gym");
    }

    [Fact]
    public async Task Rapid_habit_plus_taps_stack_optimistically_without_disabling_button()
    {
        var habit = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Drink water",
            TrackPlus = true,
            Counter = 1
        };
        var firstSave = new TaskCompletionSource<HabitItem?>();
        var secondSave = new TaskCompletionSource<HabitItem?>();
        var calls = 0;
        _boardData.IncrementHabitPlusAsync(habit.Id, Arg.Any<CancellationToken>())
            .Returns(_ => Interlocked.Increment(ref calls) == 1 ? firstSave.Task : secondSave.Task);

        var cut = _ctx.Render<BoardColumn>(parameters => parameters
            .Add(p => p.Section, BoardSection.Habit)
            .Add(p => p.Items, [habit]));

        var tap1 = cut.Find(".board-sq--good").ClickAsync();
        await cut.WaitForAssertionAsync(() =>
        {
            cut.Find(".board-sq--good").HasAttribute("disabled").Should().BeFalse();
            cut.Find(".board-habit-badge--plus").TextContent.Trim().Should().Be("2");
        }, TimeSpan.FromSeconds(5));

        var tap2 = cut.Find(".board-sq--good").ClickAsync();
        await cut.WaitForAssertionAsync(() =>
        {
            cut.Find(".board-habit-badge--plus").TextContent.Trim().Should().Be("3");
        }, TimeSpan.FromSeconds(5));

        firstSave.SetResult(habit with { Counter = 2 });
        secondSave.SetResult(habit with { Counter = 3 });
        await Task.WhenAll(tap1, tap2);
    }
}
