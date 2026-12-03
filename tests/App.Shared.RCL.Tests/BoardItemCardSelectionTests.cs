using App.Shared.RCL.Components;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Bunit;

using FluentAssertions;

using Microsoft.AspNetCore.Components;

using Microsoft.Extensions.DependencyInjection;

using MudBlazor.Services;

using NSubstitute;

namespace App.Shared.RCL.Tests;

public sealed class BoardItemCardSelectionTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly IUserDateFormatService _dateFormatService = Substitute.For<IUserDateFormatService>();

    public BoardItemCardSelectionTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddSingleton<TestUserDayService>();
        _ctx.Services.AddSingleton<IUserDayService>(sp => sp.GetRequiredService<TestUserDayService>());
        _ctx.Services.AddSingleton(_dateFormatService);
        _dateFormatService.Format(Arg.Any<DateOnly>()).Returns("2026-11-29");
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public void Selection_Mode_Shows_A_Checkbox_Instead_Of_The_Habit_Buttons()
    {
        var item = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Meditate",
        };

        var cut = _ctx.Render<BoardItemCard>(parameters => parameters
            .Add(p => p.Item, item)
            .Add(p => p.Section, BoardSection.Habit)
            .Add(p => p.SelectionMode, true));

        var box = cut.Find("button[role='checkbox']");
        box.GetAttribute("aria-checked").Should().Be("false");
        box.GetAttribute("aria-label").Should().Be("Select Meditate");
        cut.FindAll(".board-sq").Should().BeEmpty();
        cut.Markup.Should().NotContain("Options for Meditate");
    }

    [Fact]
    public void Selected_Card_Is_Checked_And_Marked()
    {
        var item = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Meditate",
        };

        var cut = _ctx.Render<BoardItemCard>(parameters => parameters
            .Add(p => p.Item, item)
            .Add(p => p.Section, BoardSection.Habit)
            .Add(p => p.SelectionMode, true)
            .Add(p => p.IsSelected, true));

        cut.Find("button[role='checkbox']").GetAttribute("aria-checked").Should().Be("true");
        cut.Find("button[role='checkbox']").GetAttribute("aria-label").Should().Be("Deselect Meditate");
        cut.Find(".board-card").ClassList.Should().Contain("board-card--selected");
    }

    [Fact]
    public void Title_Toggles_The_Row_Instead_Of_Opening_The_Editor()
    {
        var toggles = 0;
        var edits = 0;
        var item = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Meditate",
        };

        var cut = _ctx.Render<BoardItemCard>(parameters => parameters
            .Add(p => p.Item, item)
            .Add(p => p.Section, BoardSection.Habit)
            .Add(p => p.SelectionMode, true)
            .Add(p => p.OnAction, EventCallback.Factory.Create<BoardItemAction>(this, action =>
            {
                if (action == BoardItemAction.ToggleSelection)
                {
                    toggles++;
                }

                if (action == BoardItemAction.OpenEditor)
                {
                    edits++;
                }
            })));

        cut.Find(".board-card__title").Click();

        toggles.Should().Be(1);
        edits.Should().Be(0);
    }

    [Fact]
    public void Title_Opens_The_Editor_Outside_Selection_Mode()
    {
        var toggles = 0;
        var edits = 0;
        var item = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Meditate",
        };

        var cut = _ctx.Render<BoardItemCard>(parameters => parameters
            .Add(p => p.Item, item)
            .Add(p => p.Section, BoardSection.Habit)
            .Add(p => p.OnAction, EventCallback.Factory.Create<BoardItemAction>(this, action =>
            {
                if (action == BoardItemAction.ToggleSelection)
                {
                    toggles++;
                }

                if (action == BoardItemAction.OpenEditor)
                {
                    edits++;
                }
            })));

        cut.Find(".board-card__title").Click();

        edits.Should().Be(1);
        toggles.Should().Be(0);
    }

    [Fact]
    public void Due_Date_Is_Not_A_Link_While_Selecting()
    {
        var item = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "File taxes",
            TodoDueDate = new DateOnly(2026, 11, 30),
        };

        var cut = _ctx.Render<BoardItemCard>(parameters => parameters
            .Add(p => p.Item, item)
            .Add(p => p.Section, BoardSection.Todo)
            .Add(p => p.SelectionMode, true));

        cut.FindAll("a[href^='/upcoming']").Should().BeEmpty();
        cut.Markup.Should().Contain("board-todo-due");
    }

    [Fact]
    public void Checklist_Checks_Are_Disabled_While_Selecting()
    {
        var item = new DailyItem
        {
            Id = Guid.NewGuid(),
            Title = "Gym",
            DailyStartDate = new DateOnly(2026, 11, 1),
            ChecklistJson = DailyChecklistJson.Serialize([new DailyChecklistItem(Guid.NewGuid(), "Warm up")]),
        };

        var cut = _ctx.Render<BoardItemCard>(parameters => parameters
            .Add(p => p.Item, item)
            .Add(p => p.Section, BoardSection.Daily)
            .Add(p => p.SelectionMode, true));

        cut.FindAll("input[disabled]").Should().NotBeEmpty();
    }
}
