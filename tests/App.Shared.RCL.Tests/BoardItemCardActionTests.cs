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

public sealed class BoardItemCardActionTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly IUserDateFormatService _dateFormatService = Substitute.For<IUserDateFormatService>();
    private readonly List<BoardItemAction> _actions = [];

    public BoardItemCardActionTests()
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
    public void Habit_plus_button_dispatches_HabitUp()
    {
        var item = new HabitItem { Id = Guid.NewGuid(), Title = "Read", TrackPlus = true, TrackMinus = false };

        var cut = Render(item, BoardSection.Habit);
        cut.Find(".board-sq--good").Click();

        _actions.Should().ContainSingle().Which.Should().Be(BoardItemAction.HabitUp);
    }

    [Fact]
    public void Habit_minus_button_dispatches_HabitDown()
    {
        var item = new HabitItem { Id = Guid.NewGuid(), Title = "Read", TrackPlus = false, TrackMinus = true };

        var cut = Render(item, BoardSection.Habit);
        cut.Find(".board-sq--bad").Click();

        _actions.Should().ContainSingle().Which.Should().Be(BoardItemAction.HabitDown);
    }

    [Fact]
    public void Todo_checkbox_dispatches_Toggle()
    {
        var item = new TodoItem { Id = Guid.NewGuid(), Title = "Buy milk" };

        var cut = Render(item, BoardSection.Todo);
        cut.Find(".board-check").Click();

        _actions.Should().ContainSingle().Which.Should().Be(BoardItemAction.Toggle);
    }

    [Fact]
    public void Pending_marker_is_shown_only_while_the_outbox_has_the_item()
    {
        var item = new TodoItem { Id = Guid.NewGuid(), Title = "Buy milk" };

        var pending = Render(item, BoardSection.Todo, isPending: true);
        pending.FindAll(".board-pending-chip").Should().ContainSingle();

        var synced = Render(item, BoardSection.Todo, isPending: false);
        synced.FindAll(".board-pending-chip").Should().BeEmpty();
    }

    [Fact]
    public void Pending_marker_updates_when_IsPending_toggles_on_existing_card()
    {
        var item = new TodoItem { Id = Guid.NewGuid(), Title = "Buy milk" };

        var cut = Render(item, BoardSection.Todo, isPending: true);
        cut.FindAll(".board-pending-chip").Should().ContainSingle();

        cut.Render(parameters => parameters.Add(p => p.IsPending, false));
        cut.FindAll(".board-pending-chip").Should().BeEmpty();
    }

    [Fact]
    public async Task Card_menu_items_mount_lazily_when_opened()
    {
        var popovers = _ctx.Render<MudBlazor.MudPopoverProvider>();
        var item = new TodoItem { Id = Guid.NewGuid(), Title = "Buy milk" };

        var cut = Render(item, BoardSection.Todo);
        popovers.FindAll(".mud-menu-item").Should().BeEmpty();

        await cut.Find(".board-card__menu-trigger").ClickAsync();
        await popovers.WaitForAssertionAsync(() =>
            popovers.FindAll(".mud-menu-item").Should().NotBeEmpty(), TimeSpan.FromSeconds(5));
    }

    private IRenderedComponent<BoardItemCard> Render(BoardItem item, BoardSection section, bool isPending = false) =>
        _ctx.Render<BoardItemCard>(parameters => parameters
            .Add(p => p.Item, item)
            .Add(p => p.Section, section)
            .Add(p => p.IsPending, isPending)
            .Add(p => p.OnAction, EventCallback.Factory.Create<BoardItemAction>(this, _actions.Add)));
}
