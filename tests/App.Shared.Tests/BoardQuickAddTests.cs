using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using FluentAssertions;

using NSubstitute;

namespace App.Shared.Tests;

public sealed class BoardQuickAddTests
{
    private readonly IBoardDataService _board = Substitute.For<IBoardDataService>();

    [Fact]
    public async Task Habit_tags_are_applied_after_create()
    {
        var created = SetupCreate(new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Read",
        });

        var result = await BoardQuickAdd.CreateWithDetailsAsync(
            _board,
            BoardSection.Habit,
            "Read",
            "focus, morning",
            dueDate: null);

        result.Should().BeSameAs(created);
        await _board.Received(1).UpdateHabitAsync(
            created.Id,
            Arg.Is<UpdateHabitArgs>(args => args.Tags == "focus, morning"),
            Arg.Any<CancellationToken>());
        await _board.DidNotReceive().UpdateTodoAsync(
            Arg.Any<Guid>(),
            Arg.Any<UpdateTodoArgs>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Habit_due_dates_are_ignored_when_no_tags_are_present()
    {
        SetupCreate(new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Read",
        });

        await BoardQuickAdd.CreateWithDetailsAsync(
            _board,
            BoardSection.Habit,
            "Read",
            tags: null,
            dueDate: new DateOnly(2026, 3, 4));

        await _board.DidNotReceive().UpdateHabitAsync(
            Arg.Any<Guid>(),
            Arg.Any<UpdateHabitArgs>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Daily_tags_are_applied_after_create()
    {
        var created = SetupCreate(new DailyItem
        {
            Id = Guid.NewGuid(),
            Title = "Stretch",
        });

        await BoardQuickAdd.CreateWithDetailsAsync(
            _board,
            BoardSection.Daily,
            "Stretch",
            "health",
            dueDate: null);

        await _board.Received(1).UpdateDailyAsync(
            created.Id,
            Arg.Is<UpdateDailyArgs>(args => args.Tags == "health"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Todo_applies_tags_and_the_parsed_due_date()
    {
        var created = SetupCreate(new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Pay bills",
        });
        var due = new DateOnly(2026, 2, 3);

        await BoardQuickAdd.CreateWithDetailsAsync(
            _board,
            BoardSection.Todo,
            "Pay bills",
            "finance",
            due);

        await _board.Received(1).UpdateTodoAsync(
            created.Id,
            Arg.Is<UpdateTodoArgs>(args => args.Tags == "finance" && args.DueDate == due),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Todo_uses_the_default_due_date_when_the_input_has_none()
    {
        var created = SetupCreate(new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Pay bills",
        });
        var selected = new DateOnly(2026, 2, 10);

        await BoardQuickAdd.CreateWithDetailsAsync(
            _board,
            BoardSection.Todo,
            "Pay bills",
            tags: null,
            dueDate: null,
            defaultDueDate: selected);

        await _board.Received(1).UpdateTodoAsync(
            created.Id,
            Arg.Is<UpdateTodoArgs>(args => args.DueDate == selected),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Todo_keeps_the_created_due_date_when_only_tags_are_added()
    {
        var existingDue = new DateOnly(2026, 2, 20);
        var created = SetupCreate(new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Pay bills",
            TodoDueDate = existingDue,
        });

        await BoardQuickAdd.CreateWithDetailsAsync(
            _board,
            BoardSection.Todo,
            "Pay bills",
            "finance",
            dueDate: null);

        await _board.Received(1).UpdateTodoAsync(
            created.Id,
            Arg.Is<UpdateTodoArgs>(args => args.Tags == "finance" && args.DueDate == existingDue),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Todo_without_tags_or_due_dates_skips_the_update()
    {
        SetupCreate(new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Pay bills",
        });

        await BoardQuickAdd.CreateWithDetailsAsync(
            _board,
            BoardSection.Todo,
            "Pay bills",
            tags: null,
            dueDate: null);

        await _board.DidNotReceive().UpdateTodoAsync(
            Arg.Any<Guid>(),
            Arg.Any<UpdateTodoArgs>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Empty_tags_are_treated_as_no_tags()
    {
        SetupCreate(new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Pay bills",
        });

        await BoardQuickAdd.CreateWithDetailsAsync(
            _board,
            BoardSection.Todo,
            "Pay bills",
            "   ",
            dueDate: null);

        await _board.DidNotReceive().UpdateTodoAsync(
            Arg.Any<Guid>(),
            Arg.Any<UpdateTodoArgs>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_client_item_id_is_forwarded_to_create()
    {
        var itemId = Guid.NewGuid();
        var created = new TodoItem
        {
            Id = itemId,
            Title = "Pay bills",
        };
        _board.CreateItemAsync(BoardSection.Todo, "Pay bills", Arg.Is<Guid?>(id => id == itemId), Arg.Any<CancellationToken>())
            .Returns(created);

        var result = await BoardQuickAdd.CreateWithDetailsAsync(
            _board,
            BoardSection.Todo,
            "Pay bills",
            tags: null,
            dueDate: null,
            itemId: itemId);

        result.Should().BeSameAs(created);
        await _board.Received(1).CreateItemAsync(
            BoardSection.Todo,
            "Pay bills",
            Arg.Is<Guid?>(id => id == itemId),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Enrichment_failure_does_not_lose_the_created_item()
    {
        var created = SetupCreate(new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Pay bills",
        });
        _board.UpdateTodoAsync(
                Arg.Any<Guid>(),
                Arg.Any<UpdateTodoArgs>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromException<BoardItem?>(new InvalidOperationException("boom")));

        var result = await BoardQuickAdd.CreateWithDetailsAsync(
            _board,
            BoardSection.Todo,
            "Pay bills",
            "finance",
            new DateOnly(2026, 2, 3));

        result.Should().BeSameAs(created);
    }

    private BoardItem SetupCreate(BoardItem created)
    {
        _board.CreateItemAsync(
                Arg.Any<BoardSection>(),
                Arg.Any<string>(),
                Arg.Any<Guid?>(),
                Arg.Any<CancellationToken>())
            .Returns(created);
        return created;
    }
}
