using App.Shared.RCL.Components;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

using MudBlazor;

using NSubstitute;

namespace App.Shared.Tests;

public sealed class UndoServiceTests : IDisposable
{
    private readonly ISnackbar _snackbar = Substitute.For<ISnackbar>();
    private readonly INotificationSettingsService _settingsService = Substitute.For<INotificationSettingsService>();
    private readonly INotificationSettingsRules _notificationRules = Substitute.For<INotificationSettingsRules>();
    private readonly UndoService _undoService;

    public UndoServiceTests()
    {
        _settingsService.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new NotificationSettings()));
        _notificationRules.UndoVisibleStateDurationMs(Arg.Any<NotificationToastDuration>())
            .Returns(12_000);

        _undoService = new UndoService(_snackbar, _settingsService, _notificationRules, NullLogger<UndoService>.Instance);
    }

    public void Dispose()
    {
        _undoService.Dispose();
    }

    [Fact]
    public void CanUndo_should_be_false_initially()
    {
        _undoService.CanUndo.Should().BeFalse();
        _undoService.LastActionDescription.Should().BeNull();
    }

    [Fact]
    public void RegisterUndo_should_push_to_stack_and_notify()
    {
        var actionCalled = false;
        var stateChangedCalled = false;
        _undoService.OnStateChanged += (_, _) => stateChangedCalled = true;

        _undoService.RegisterUndo("Test Action", () =>
        {
            actionCalled = true;
            return Task.CompletedTask;
        });

        _undoService.CanUndo.Should().BeTrue();
        _undoService.LastActionDescription.Should().Be("Test Action");
        stateChangedCalled.Should().BeTrue();
        actionCalled.Should().BeFalse();
    }

    [Fact]
    public async Task UndoAsync_should_execute_action_and_pop_from_stack()
    {
        var actionCalled = false;
        var undoPerformedCalled = false;

        _undoService.RegisterUndo("Test Action", () =>
        {
            actionCalled = true;
            return Task.CompletedTask;
        });
        _undoService.OnUndoPerformed += (_, _) => undoPerformedCalled = true;

        await _undoService.UndoAsync();

        actionCalled.Should().BeTrue();
        undoPerformedCalled.Should().BeTrue();
        _undoService.CanUndo.Should().BeFalse();
    }

    [Fact]
    public async Task BeginBatch_should_group_multiple_actions_into_one()
    {
        var action1Called = false;
        var action2Called = false;

        using (_undoService.BeginBatch("Batch Action"))
        {
            _undoService.RegisterUndo("Sub 1", () =>
            {
                action1Called = true;
                return Task.CompletedTask;
            });
            _undoService.RegisterUndo("Sub 2", () =>
            {
                action2Called = true;
                return Task.CompletedTask;
            });
        }

        _undoService.CanUndo.Should().BeTrue();
        _undoService.LastActionDescription.Should().Be("Batch Action");

        await _undoService.UndoAsync();

        action1Called.Should().BeTrue();
        action2Called.Should().BeTrue();
        _undoService.CanUndo.Should().BeFalse();
    }

    [Fact]
    public async Task UndoAsync_specific_id_should_only_undo_that_action()
    {
        List<string> undone = [];

        var firstId = _undoService.RegisterUndo("First", () =>
        {
            undone.Add("first");
            return Task.CompletedTask;
        }, ["item:a:title"]);
        _undoService.RegisterUndo("Second", () =>
        {
            undone.Add("second");
            return Task.CompletedTask;
        }, ["item:b:title"]);
        _undoService.RegisterUndo("Third", () =>
        {
            undone.Add("third");
            return Task.CompletedTask;
        }, ["item:c:title"]);

        await _undoService.UndoAsync(firstId);

        undone.Should().Equal("first");
        _undoService.CanUndo.Should().BeTrue();
        _undoService.LastActionDescription.Should().Be("Third");
    }

    [Fact]
    public async Task UndoAsync_out_of_order_with_overlapping_keys_should_cascade_newer_first()
    {
        List<string> undone = [];

        var firstId = _undoService.RegisterUndo("First", () =>
        {
            undone.Add("first");
            return Task.CompletedTask;
        }, ["item:x:title"]);
        _undoService.RegisterUndo("Second", () =>
        {
            undone.Add("second");
            return Task.CompletedTask;
        }, ["item:x:title"]);
        _undoService.RegisterUndo("Third", () =>
        {
            undone.Add("third");
            return Task.CompletedTask;
        }, ["item:z:notes"]);

        await _undoService.UndoAsync(firstId);

        undone.Should().Equal("second", "first");
        _undoService.CanUndo.Should().BeTrue();
        _undoService.LastActionDescription.Should().Be("Third");

        // The disjoint third action stays pending and is still undoable.
        await _undoService.UndoAsync();
        undone.Should().Equal("second", "first", "third");
        _undoService.CanUndo.Should().BeFalse();
    }

    [Fact]
    public async Task UndoAsync_prefix_keys_should_cascade()
    {
        List<string> undone = [];

        var firstId = _undoService.RegisterUndo("Create", () =>
        {
            undone.Add("create");
            return Task.CompletedTask;
        }, ["item:x"]);
        _undoService.RegisterUndo("Edit", () =>
        {
            undone.Add("edit");
            return Task.CompletedTask;
        }, ["item:x:title"]);

        await _undoService.UndoAsync(firstId);

        undone.Should().Equal("edit", "create");
        _undoService.CanUndo.Should().BeFalse();
    }

    [Fact]
    public async Task UndoAsync_when_actions_have_no_keys_should_cascade_all_newer()
    {
        List<string> undone = [];

        var firstId = _undoService.RegisterUndo("First", () =>
        {
            undone.Add("first");
            return Task.CompletedTask;
        });
        _undoService.RegisterUndo("Second", () =>
        {
            undone.Add("second");
            return Task.CompletedTask;
        }, ["item:y:title"]);
        _undoService.RegisterUndo("Third", () =>
        {
            undone.Add("third");
            return Task.CompletedTask;
        });

        await _undoService.UndoAsync(firstId);

        undone.Should().Equal("third", "second", "first");
        _undoService.CanUndo.Should().BeFalse();
    }

    [Fact]
    public async Task UndoAsync_middle_action_should_cascade_newer_and_preserve_older()
    {
        List<string> undone = [];

        _undoService.RegisterUndo("First", () =>
        {
            undone.Add("first");
            return Task.CompletedTask;
        });
        var secondId = _undoService.RegisterUndo("Second", () =>
        {
            undone.Add("second");
            return Task.CompletedTask;
        });
        _undoService.RegisterUndo("Third", () =>
        {
            undone.Add("third");
            return Task.CompletedTask;
        });

        await _undoService.UndoAsync(secondId);

        // Keyless actions may touch anything, so the newer Third is undone first.
        undone.Should().Equal("third", "second");
        _undoService.CanUndo.Should().BeTrue();
        _undoService.LastActionDescription.Should().Be("First");

        // Next parameterless undo pops "First"
        await _undoService.UndoAsync();
        undone.Should().Equal("third", "second", "first");
        _undoService.CanUndo.Should().BeFalse();
    }

    [Fact]
    public async Task UndoAsync_dismisses_only_target_toast_snackbar()
    {
        var firstId = _undoService.RegisterUndo("First", () => Task.CompletedTask, ["item:a:title"]);
        var secondId = _undoService.RegisterUndo("Second", () => Task.CompletedTask, ["item:b:title"]);

        await _undoService.UndoAsync(firstId);

        _snackbar.Received(1).RemoveByKey($"habitinator-undo-{firstId:N}");
        _snackbar.DidNotReceive().RemoveByKey($"habitinator-undo-{secondId:N}");
    }

    [Fact]
    public async Task UndoAsync_older_then_newer_action()
    {
        List<string> undone = [];

        var firstId = _undoService.RegisterUndo("First", () =>
        {
            undone.Add("first");
            return Task.CompletedTask;
        }, ["item:a:title"]);
        var secondId = _undoService.RegisterUndo("Second", () =>
        {
            undone.Add("second");
            return Task.CompletedTask;
        }, ["item:b:title"]);

        await _undoService.UndoAsync(firstId);
        await _undoService.UndoAsync(secondId);

        undone.Should().Equal("first", "second");
    }

    [Fact]
    public async Task UndoAsync_nonexistent_id_should_noop()
    {
        var actionCalled = false;
        _undoService.RegisterUndo("First", () =>
        {
            actionCalled = true;
            return Task.CompletedTask;
        });

        await _undoService.UndoAsync(Guid.NewGuid());

        actionCalled.Should().BeFalse();
        _undoService.CanUndo.Should().BeTrue();
    }

    [Fact]
    public async Task UndoAsync_out_of_order_sequence_cascades_newer_keyless_actions()
    {
        List<string> undone = [];

        _undoService.RegisterUndo("A", () =>
        {
            undone.Add("A");
            return Task.CompletedTask;
        });
        var idB = _undoService.RegisterUndo("B", () =>
        {
            undone.Add("B");
            return Task.CompletedTask;
        });
        _undoService.RegisterUndo("C", () =>
        {
            undone.Add("C");
            return Task.CompletedTask;
        });
        _undoService.RegisterUndo("D", () =>
        {
            undone.Add("D");
            return Task.CompletedTask;
        });

        // Undo B first. Keyless actions may touch anything, so D and C cascade first.
        await _undoService.UndoAsync(idB);
        undone.Should().Equal("D", "C", "B");
        _undoService.LastActionDescription.Should().Be("A");

        // Ctrl+Z (parameterless) pops the remaining A.
        await _undoService.UndoAsync();
        undone.Should().Equal("D", "C", "B", "A");
        _undoService.CanUndo.Should().BeFalse();
    }

    [Fact]
    public async Task UndoAsync_concurrent_calls_should_not_block()
    {
        var tcs1 = new TaskCompletionSource();
        var tcs2 = new TaskCompletionSource();
        List<string> undone = [];

        _undoService.RegisterUndo("First", async () =>
        {
            await tcs1.Task;
            undone.Add("first");
        });
        _undoService.RegisterUndo("Second", async () =>
        {
            await tcs2.Task;
            undone.Add("second");
        });

        var task2 = _undoService.UndoAsync();
        var task1 = _undoService.UndoAsync();

        tcs2.SetResult();
        tcs1.SetResult();

        await Task.WhenAll(task1, task2);

        undone.Should().Equal("second", "first");
    }
    [Fact]
    public async Task RedoAsync_should_reapply_the_undone_action()
    {
        List<string> log = [];

        _undoService.RegisterUndo("First", () =>
        {
            log.Add("undo");
            return Task.CompletedTask;
        }, () =>
        {
            log.Add("redo");
            return Task.CompletedTask;
        }, []);

        await _undoService.UndoAsync();
        _undoService.CanRedo.Should().BeTrue();
        _undoService.LastRedoDescription.Should().Be("First");

        await _undoService.RedoAsync();

        log.Should().Equal("undo", "redo");
        _undoService.CanRedo.Should().BeFalse();
        _undoService.CanUndo.Should().BeTrue();
        _undoService.LastActionDescription.Should().Be("First");
    }

    [Fact]
    public async Task UndoAsync_should_offer_a_redo_toast_for_the_undone_action()
    {
        var id = _undoService.RegisterUndo(
            "First",
            () => Task.CompletedTask,
            () => Task.CompletedTask,
            []);

        await _undoService.UndoAsync();

        _snackbar.Received(1).Add<UndoToastContent>(
            Arg.Is<Dictionary<string, object>>(parameters =>
                (string)parameters[nameof(UndoToastContent.ActionLabel)] == "Redo"),
            Arg.Any<Severity>(),
            Arg.Any<Action<SnackbarOptions>>(),
            $"habitinator-redo-{id:N}");
    }

    [Fact]
    public async Task RedoAsync_should_dismiss_the_redo_toast()
    {
        var id = _undoService.RegisterUndo(
            "First",
            () => Task.CompletedTask,
            () => Task.CompletedTask,
            []);

        await _undoService.UndoAsync();
        await _undoService.RedoAsync();

        _snackbar.Received(1).RemoveByKey($"habitinator-redo-{id:N}");
    }

    [Fact]
    public async Task New_action_should_dismiss_the_redo_toast()
    {
        var id = _undoService.RegisterUndo(
            "First",
            () => Task.CompletedTask,
            () => Task.CompletedTask,
            []);

        await _undoService.UndoAsync();
        _undoService.RegisterUndo("Second", () => Task.CompletedTask, () => Task.CompletedTask, []);

        _snackbar.Received(1).RemoveByKey($"habitinator-redo-{id:N}");
    }

    [Fact]
    public async Task RedoAsync_without_a_redo_func_should_leave_the_redo_history_empty()
    {
        _undoService.RegisterUndo("First", () => Task.CompletedTask);

        await _undoService.UndoAsync();

        _undoService.CanRedo.Should().BeFalse();
        _undoService.RedoHistory.Should().BeEmpty();
    }

    [Fact]
    public async Task New_action_should_clear_the_redo_history()
    {
        _undoService.RegisterUndo("First", () => Task.CompletedTask, () => Task.CompletedTask, []);

        await _undoService.UndoAsync();
        _undoService.CanRedo.Should().BeTrue();

        _undoService.RegisterUndo("Second", () => Task.CompletedTask, () => Task.CompletedTask, []);

        _undoService.CanRedo.Should().BeFalse();
        _undoService.RedoHistory.Should().BeEmpty();
    }

    [Fact]
    public async Task RedoAsync_should_replay_a_cascade_in_original_order()
    {
        List<string> log = [];
        Func<Task> Record(string name) => () =>
        {
            log.Add(name);
            return Task.CompletedTask;
        };

        var firstId = _undoService.RegisterUndo("First", Record("undo-first"), Record("redo-first"), ["item:x"]);
        _undoService.RegisterUndo("Second", Record("undo-second"), Record("redo-second"), ["item:x"]);
        _undoService.RegisterUndo("Third", Record("undo-third"), Record("redo-third"), ["item:y"]);

        await _undoService.UndoAsync(firstId);
        log.Should().Equal("undo-second", "undo-first");

        await _undoService.RedoAsync();

        log.Should().Equal("undo-second", "undo-first", "redo-first", "redo-second");
        _undoService.CanRedo.Should().BeFalse();
        _undoService.LastActionDescription.Should().Be("Second");
    }

    [Fact]
    public async Task RedoAsync_older_entry_should_replay_newer_entries_first()
    {
        List<string> log = [];
        Func<Task> Record(string name) => () =>
        {
            log.Add(name);
            return Task.CompletedTask;
        };

        var firstId = _undoService.RegisterUndo("First", Record("undo-first"), Record("redo-first"), ["item:a"]);
        var secondId = _undoService.RegisterUndo("Second", Record("undo-second"), Record("redo-second"), ["item:b"]);

        await _undoService.UndoAsync(secondId);
        await _undoService.UndoAsync(firstId);
        log.Should().Equal("undo-second", "undo-first");

        await _undoService.RedoAsync(secondId);

        log.Should().Equal("undo-second", "undo-first", "redo-first", "redo-second");
        _undoService.CanRedo.Should().BeFalse();
        _undoService.LastActionDescription.Should().Be("Second");
    }

    [Fact]
    public async Task BeginBatch_should_redo_sub_actions_in_original_order()
    {
        List<string> log = [];
        Func<Task> Record(string name) => () =>
        {
            log.Add(name);
            return Task.CompletedTask;
        };

        using (_undoService.BeginBatch("Batch"))
        {
            _undoService.RegisterUndo("Sub 1", Record("undo-1"), Record("redo-1"), []);
            _undoService.RegisterUndo("Sub 2", Record("undo-2"), Record("redo-2"), []);
        }

        await _undoService.UndoAsync();
        log.Should().Equal("undo-2", "undo-1");

        await _undoService.RedoAsync();

        log.Should().Equal("undo-2", "undo-1", "redo-1", "redo-2");
        _undoService.LastActionDescription.Should().Be("Batch");
    }

    [Fact]
    public async Task Histories_should_list_the_newest_entry_first()
    {
        _undoService.RegisterUndo("First", () => Task.CompletedTask, () => Task.CompletedTask, []);
        _undoService.RegisterUndo("Second", () => Task.CompletedTask, () => Task.CompletedTask, []);

        _undoService.UndoHistory.Select(e => e.Description).Should().Equal("Second", "First");
        _undoService.RedoHistory.Should().BeEmpty();

        await _undoService.UndoAsync();

        _undoService.UndoHistory.Select(e => e.Description).Should().Equal("First");
        _undoService.RedoHistory.Select(e => e.Description).Should().Equal("Second");
    }

    [Fact]
    public async Task RedoAsync_failure_should_keep_the_failed_entry()
    {
        _undoService.RegisterUndo("First", () => Task.CompletedTask, () => throw new InvalidOperationException("boom"), []);

        await _undoService.UndoAsync();
        await _undoService.RedoAsync();

        _undoService.CanRedo.Should().BeTrue();
        _undoService.CanUndo.Should().BeFalse();
    }
}

public sealed class UndoableBoardDataServiceTests
{
    private readonly IBoardDataService _inner = Substitute.For<IBoardDataService>();
    private readonly IUndoService _undoService = Substitute.For<IUndoService>();
    private readonly UndoableBoardDataService _undoableService;

    public UndoableBoardDataServiceTests()
    {
        _undoableService = new UndoableBoardDataService(_inner, _undoService);
    }

    [Fact]
    public async Task CreateItemAsync_should_register_undo_with_delete()
    {
        var item = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "New Task",
        };
        _inner.CreateItemAsync(BoardSection.Todo, "New Task", Arg.Any<Guid?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem>(item));
        _undoService.IsUndoing.Returns(false);

        await _undoableService.CreateItemAsync(BoardSection.Todo, "New Task");

        _undoService.Received(1).RegisterUndo(
            Arg.Is("Add \"New Task\""),
            Arg.Any<Func<Task>>(),
            Arg.Any<Func<Task>>(),
            Arg.Any<IReadOnlyCollection<string>>(),
            Arg.Any<UndoReplayGroup>());
    }

    [Fact]
    public async Task RenameItemAsync_should_register_undo_with_old_name()
    {
        var item = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Old Task",
        };
        _inner.GetItemAsync(item.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(item));
        _inner.RenameItemAsync(BoardSection.Habit, item.Id, "New Task", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(new TodoItem
            {
                Id = item.Id,
                Title = "New Task",
            }));
        _undoService.IsUndoing.Returns(false);

        await _undoableService.RenameItemAsync(BoardSection.Habit, item.Id, "New Task");

        _undoService.Received(1).RegisterUndo(
            Arg.Is("Rename \"Old Task\" to \"New Task\""),
            Arg.Any<Func<Task>>(),
            Arg.Any<Func<Task>>(),
            Arg.Any<IReadOnlyCollection<string>>(),
            Arg.Any<UndoReplayGroup>());
    }

    [Fact]
    public async Task MoveItemAsync_registers_undo_that_moves_back_and_restores_the_fields()
    {
        var item = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Read",
            Tags = "focus",
            IsCompleted = true,
            TodoDueDate = new DateOnly(2027, 1, 31),
            TodoRepeat = TodoRepeatType.Monthly,
        };
        _inner.GetItemAsync(item.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(item));
        _inner.MoveItemAsync(BoardSection.Todo, BoardSection.Daily, item.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(new DailyItem { Id = item.Id, Title = "Read" }));
        _undoService.IsUndoing.Returns(false);
        Func<Task>? undo = null;
        _undoService.When(x => x.RegisterUndo(
                Arg.Any<string>(),
                Arg.Any<Func<Task>>(),
                Arg.Any<Func<Task>>(),
                Arg.Any<IReadOnlyCollection<string>>(),
                Arg.Any<UndoReplayGroup>()))
            .Do(call => undo = (Func<Task>)call[1]!);

        await _undoableService.MoveItemAsync(BoardSection.Todo, BoardSection.Daily, item.Id);

        _undoService.Received(1).RegisterUndo(
            Arg.Is("Move \"Read\" to Dailies"),
            Arg.Any<Func<Task>>(),
            Arg.Any<Func<Task>>(),
            Arg.Any<IReadOnlyCollection<string>>(),
            Arg.Any<UndoReplayGroup>());
        undo.Should().NotBeNull();

        await undo();

        await _inner.Received(1).MoveItemAsync(
            BoardSection.Daily,
            BoardSection.Todo,
            item.Id,
            Arg.Any<CancellationToken>());
        await _inner.Received(1).UpdateTodoAsync(
            item.Id,
            Arg.Is<UpdateTodoArgs>(args =>
                args.Title == "Read"
                && args.Tags == "focus"
                && args.DueDate == new DateOnly(2027, 1, 31)
                && args.Repeat == TodoRepeatType.Monthly),
            Arg.Any<CancellationToken>());
        await _inner.Received(1).ToggleItemAsync(BoardSection.Todo, item.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateItemAsync_with_zalgo_title_should_register_undo_with_sanitized_title()
    {
        const string zalgoTitle = "k\u0300\u0301\u0302\u0303\u0304a\u0300\u0301\u0302\u0303\u0304r\u0300\u0301\u0302\u0303\u0304o\u0300\u0301\u0302\u0303\u0304l\u0300\u0301\u0302\u0303\u0304y\u0300\u0301\u0302\u0303\u0304";
        var item = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "karoly",
        };
        _inner.CreateItemAsync(BoardSection.Todo, zalgoTitle, Arg.Any<Guid?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem>(item));
        _undoService.IsUndoing.Returns(false);

        await _undoableService.CreateItemAsync(BoardSection.Todo, zalgoTitle);

        _undoService.Received(1).RegisterUndo(
            Arg.Is("Add \"karoly\""),
            Arg.Any<Func<Task>>(),
            Arg.Any<Func<Task>>(),
            Arg.Any<IReadOnlyCollection<string>>(),
            Arg.Any<UndoReplayGroup>());
    }

    [Fact]
    public async Task RenameItemAsync_with_zalgo_title_should_register_undo_with_sanitized_title()
    {
        var item = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Old Task",
        };
        _inner.GetItemAsync(item.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(item));
        const string zalgoTitle = "k\u0300\u0301\u0302\u0303\u0304a\u0300\u0301\u0302\u0303\u0304r\u0300\u0301\u0302\u0303\u0304o\u0300\u0301\u0302\u0303\u0304l\u0300\u0301\u0302\u0303\u0304y\u0300\u0301\u0302\u0303\u0304";
        _inner.RenameItemAsync(BoardSection.Habit, item.Id, zalgoTitle, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(new TodoItem
            {
                Id = item.Id,
                Title = "karoly",
            }));
        _undoService.IsUndoing.Returns(false);

        await _undoableService.RenameItemAsync(BoardSection.Habit, item.Id, zalgoTitle);

        _undoService.Received(1).RegisterUndo(
            Arg.Is("Rename \"Old Task\" to \"karoly\""),
            Arg.Any<Func<Task>>(),
            Arg.Any<Func<Task>>(),
            Arg.Any<IReadOnlyCollection<string>>(),
            Arg.Any<UndoReplayGroup>());
    }

    [Fact]
    public async Task DeleteItemAsync_should_register_undo_with_recreate()
    {
        var item = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Deleted Todo",
        };
        _inner.GetItemAsync(item.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(item));
        _inner.DeleteItemAsync(BoardSection.Todo, item.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(true));
        _undoService.IsUndoing.Returns(false);

        await _undoableService.DeleteItemAsync(BoardSection.Todo, item.Id);

        _undoService.Received(1).RegisterUndo(
            Arg.Is("Delete \"Deleted Todo\""),
            Arg.Any<Func<Task>>(),
            Arg.Any<Func<Task>>(),
            Arg.Any<IReadOnlyCollection<string>>(),
            Arg.Any<UndoReplayGroup>());
    }

    [Fact]
    public async Task DeleteItemAsync_redo_should_delete_the_item_again()
    {
        var item = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Deleted Todo",
        };
        _inner.GetItemAsync(item.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(item));
        _inner.DeleteItemAsync(BoardSection.Todo, item.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(true));
        _undoService.IsUndoing.Returns(false);
        Func<Task>? redo = null;
        _undoService.RegisterUndo(
                Arg.Any<string>(),
                Arg.Any<Func<Task>>(),
                Arg.Any<Func<Task>>(),
                Arg.Any<IReadOnlyCollection<string>>(),
                Arg.Any<UndoReplayGroup>())
            .Returns(call =>
            {
                redo = call.ArgAt<Func<Task>>(2);
                return Guid.NewGuid();
            });

        await _undoableService.DeleteItemAsync(BoardSection.Todo, item.Id);

        redo.Should().NotBeNull();
        if (redo is null)
        {
            throw new InvalidOperationException("Delete did not register redo.");
        }

        await redo();
        await _inner.Received(2).DeleteItemAsync(BoardSection.Todo, item.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReplayAsync_restores_a_created_item_by_deleting_it()
    {
        var item = new TodoItem { Id = Guid.NewGuid(), Title = "New task" };
        _inner.GetItemAsync(item.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(item));
        _inner.DeleteItemAsync(BoardSection.Todo, item.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(true));

        var replayed = await _undoableService.ReplayAsync(
            new UndoReplayRecord(item.Id, BoardSection.Todo, null, item),
            redo: false,
            CancellationToken.None);

        replayed.Should().BeTrue();
        await _inner.Received(1).DeleteItemAsync(BoardSection.Todo, item.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReplayAsync_rejects_a_changed_item()
    {
        var after = new TodoItem { Id = Guid.NewGuid(), Title = "Read" };
        var current = after with { Title = "Read later" };
        _inner.GetItemAsync(after.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(current));

        var replayed = await _undoableService.ReplayAsync(
            new UndoReplayRecord(after.Id, BoardSection.Todo, after with { IsCompleted = false }, after),
            redo: false,
            CancellationToken.None);

        replayed.Should().BeFalse();
        await _inner.DidNotReceive().DeleteItemAsync(
            Arg.Any<BoardSection>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await _inner.DidNotReceive().UpdateTodoAsync(
            Arg.Any<Guid>(), Arg.Any<UpdateTodoArgs>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReplayAsync_undo_restores_the_before_snapshot_fields()
    {
        var before = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Old title",
            Notes = "Keep",
            TodoDueDate = new DateOnly(2026, 12, 2),
        };
        var after = before with { Title = "New title" };
        _inner.GetItemAsync(before.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(after));
        _inner.UpdateTodoAsync(before.Id, Arg.Any<UpdateTodoArgs>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(before));

        var replayed = await _undoableService.ReplayAsync(
            new UndoReplayRecord(before.Id, BoardSection.Todo, before, after),
            redo: false,
            CancellationToken.None);

        replayed.Should().BeTrue();
        await _inner.Received(1).UpdateTodoAsync(
            before.Id,
            Arg.Is<UpdateTodoArgs>(args => args.Title == "Old title" && args.Notes == "Keep"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReplayAsync_redo_restores_the_after_snapshot_fields()
    {
        var before = new TodoItem { Id = Guid.NewGuid(), Title = "Old title" };
        var after = before with { Title = "New title" };
        _inner.GetItemAsync(before.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(before));
        _inner.UpdateTodoAsync(before.Id, Arg.Any<UpdateTodoArgs>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(after));

        var replayed = await _undoableService.ReplayAsync(
            new UndoReplayRecord(before.Id, BoardSection.Todo, before, after),
            redo: true,
            CancellationToken.None);

        replayed.Should().BeTrue();
        await _inner.Received(1).UpdateTodoAsync(
            before.Id,
            Arg.Is<UpdateTodoArgs>(args => args.Title == "New title"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReplayAsync_matches_items_whose_server_timestamps_moved()
    {
        var before = new TodoItem { Id = Guid.NewGuid(), Title = "Old title" };
        var after = before with { Title = "New title" };
        var current = after with { ServerUpdatedAtUtc = DateTimeOffset.UtcNow };
        _inner.GetItemAsync(before.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(current));
        _inner.UpdateTodoAsync(before.Id, Arg.Any<UpdateTodoArgs>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(before));

        var replayed = await _undoableService.ReplayAsync(
            new UndoReplayRecord(before.Id, BoardSection.Todo, before, after),
            redo: false,
            CancellationToken.None);

        replayed.Should().BeTrue();
    }

    [Fact]
    public async Task ToggleItemAsync_should_register_undo_with_toggle()
    {
        var item = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Task",
            IsCompleted = true,
        };
        _inner.ToggleItemAsync(BoardSection.Todo, item.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(item));
        _undoService.IsUndoing.Returns(false);

        await _undoableService.ToggleItemAsync(BoardSection.Todo, item.Id);

        _undoService.Received(1).RegisterUndo(
            Arg.Is("Complete \"Task\""),
            Arg.Any<Func<Task>>(),
            Arg.Any<Func<Task>>(),
            Arg.Any<IReadOnlyCollection<string>>());
    }

    [Fact]
    public async Task UpdateHabitAsync_sort_only_should_register_undo_and_restore_sort_order()
    {
        var item = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Habit",
            SortOrder = 1.0,
        };
        var current = item;
        _inner.GetItemAsync(item.Id, Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<BoardItem?>(current));
        _inner.UpdateHabitAsync(item.Id, Arg.Any<UpdateHabitArgs>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var args = call.ArgAt<UpdateHabitArgs>(1);
                current = current with { SortOrder = args.SortOrder ?? current.SortOrder };
                return Task.FromResult<BoardItem?>(current);
            });
        _undoService.IsUndoing.Returns(false);

        Func<Task>? undo = null;
        Func<Task>? redo = null;
        _undoService.RegisterUndo(
                Arg.Any<string>(),
                Arg.Any<Func<Task>>(),
                Arg.Any<Func<Task>>(),
                Arg.Any<IReadOnlyCollection<string>>(),
                Arg.Any<UndoReplayGroup>())
            .Returns(call =>
            {
                undo = call.ArgAt<Func<Task>>(1);
                redo = call.ArgAt<Func<Task>>(2);
                return Guid.NewGuid();
            });

        await _undoableService.UpdateHabitAsync(
            item.Id,
            UpdateHabitArgs.From(item) with { SortOrder = 2.0 });

        _undoService.Received(1).RegisterUndo(
            Arg.Is("Reorder \"Habit\""),
            Arg.Any<Func<Task>>(),
            Arg.Any<Func<Task>>(),
            Arg.Is<IReadOnlyCollection<string>>(keys => keys.Contains($"item:{item.Id:N}:sortorder")),
            Arg.Any<UndoReplayGroup>());
        current.SortOrder.Should().Be(2.0);

        await undo!();
        current.SortOrder.Should().Be(1.0);

        await redo!();
        current.SortOrder.Should().Be(2.0);
    }

    [Fact]
    public async Task UpdateDailyAsync_and_UpdateTodoAsync_sort_only_should_register_undo_and_restore_sort_order()
    {
        var daily = new DailyItem { Id = Guid.NewGuid(), Title = "Daily", SortOrder = 10.0 };
        var todo = new TodoItem { Id = Guid.NewGuid(), Title = "Todo", SortOrder = 20.0 };
        BoardItem currentDaily = daily;
        BoardItem currentTodo = todo;

        _inner.GetItemAsync(daily.Id, Arg.Any<CancellationToken>()).Returns(_ => Task.FromResult<BoardItem?>(currentDaily));
        _inner.GetItemAsync(todo.Id, Arg.Any<CancellationToken>()).Returns(_ => Task.FromResult<BoardItem?>(currentTodo));
        _inner.UpdateDailyAsync(daily.Id, Arg.Any<UpdateDailyArgs>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var args = call.ArgAt<UpdateDailyArgs>(1);
                currentDaily = ((DailyItem)currentDaily) with { SortOrder = args.SortOrder ?? currentDaily.SortOrder };
                return Task.FromResult<BoardItem?>(currentDaily);
            });
        _inner.UpdateTodoAsync(todo.Id, Arg.Any<UpdateTodoArgs>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var args = call.ArgAt<UpdateTodoArgs>(1);
                currentTodo = ((TodoItem)currentTodo) with { SortOrder = args.SortOrder ?? currentTodo.SortOrder };
                return Task.FromResult<BoardItem?>(currentTodo);
            });

        using var realUndo = CreateRealUndoService();
        var undoable = new UndoableBoardDataService(_inner, realUndo);

        await undoable.UpdateDailyAsync(daily.Id, UpdateDailyArgs.From(daily) with { SortOrder = 1.5 });
        await undoable.UpdateTodoAsync(todo.Id, UpdateTodoArgs.From(todo) with { SortOrder = 2.5 });

        realUndo.UndoHistory.Select(e => e.Description).Should().Equal("Reorder \"Todo\"", "Reorder \"Daily\"");

        await realUndo.UndoAsync();
        currentTodo.SortOrder.Should().Be(20.0);

        await realUndo.UndoAsync();
        currentDaily.SortOrder.Should().Be(10.0);

        await realUndo.RedoAsync();
        currentDaily.SortOrder.Should().Be(1.5);
    }

    [Fact]
    public async Task UpdateHabitAsync_with_title_change_should_register_undo()
    {
        var item = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Habit",
            SortOrder = 1.0,
        };
        _inner.GetItemAsync(item.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(item));
        _inner.UpdateHabitAsync(
                Arg.Any<Guid>(), Arg.Any<UpdateHabitArgs>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(item with { Title = "Renamed" }));
        _undoService.IsUndoing.Returns(false);

        await _undoableService.UpdateHabitAsync(
            item.Id,
            new UpdateHabitArgs(
                "Renamed", item.Notes, item.Tags,
                item.TrackPlus, item.TrackMinus, item.ResetPeriod,
                item.Counter, item.NegativeCounter, item.ChecklistJson, SortOrder: 2.0));

        _undoService.Received(1).RegisterUndo(
            Arg.Is("Edit \"Habit\""),
            Arg.Any<Func<Task>>(),
            Arg.Any<Func<Task>>(),
            Arg.Any<IReadOnlyCollection<string>>(),
            Arg.Any<UndoReplayGroup>());
    }

    [Fact]
    public async Task UpdateHabitAsync_target_change_should_register_undo_and_restore_target()
    {
        var item = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Habit",
            TargetCount = 5,
        };
        var edited = item with { TargetCount = 8 };
        _inner.GetItemAsync(item.Id, Arg.Any<CancellationToken>())
            .Returns(
                Task.FromResult<BoardItem?>(item),
                Task.FromResult<BoardItem?>(edited));
        _inner.UpdateHabitAsync(item.Id, Arg.Any<UpdateHabitArgs>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(edited));
        _undoService.IsUndoing.Returns(false);

        Func<Task>? undo = null;
        _undoService.RegisterUndo(Arg.Any<string>(), Arg.Any<Func<Task>>(), Arg.Any<Func<Task>>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<UndoReplayGroup>())
            .Returns(call =>
            {
                undo = call.ArgAt<Func<Task>>(1);
                return Guid.NewGuid();
            });

        await _undoableService.UpdateHabitAsync(item.Id, UpdateHabitArgs.From(item) with { TargetCount = 8 });

        undo.Should().NotBeNull();
        if (undo is null)
        {
            throw new InvalidOperationException("Target-count edit did not register undo.");
        }

        await undo();
        await _inner.Received(1).UpdateHabitAsync(
            item.Id,
            Arg.Is<UpdateHabitArgs>(args => args.TargetCount == 5),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpdateDailyAsync_weekday_change_should_register_undo_and_restore_weekdays()
    {
        var item = new DailyItem
        {
            Id = Guid.NewGuid(),
            Title = "Daily",
            DailyWeekdays = 1,
        };
        var edited = item with { DailyWeekdays = 3 };
        _inner.GetItemAsync(item.Id, Arg.Any<CancellationToken>())
            .Returns(
                Task.FromResult<BoardItem?>(item),
                Task.FromResult<BoardItem?>(edited));
        _inner.UpdateDailyAsync(item.Id, Arg.Any<UpdateDailyArgs>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(edited));
        _undoService.IsUndoing.Returns(false);

        Func<Task>? undo = null;
        _undoService.RegisterUndo(Arg.Any<string>(), Arg.Any<Func<Task>>(), Arg.Any<Func<Task>>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<UndoReplayGroup>())
            .Returns(call =>
            {
                undo = call.ArgAt<Func<Task>>(1);
                return Guid.NewGuid();
            });

        await _undoableService.UpdateDailyAsync(item.Id, UpdateDailyArgs.From(item) with { Weekdays = 3 });

        undo.Should().NotBeNull();
        if (undo is null)
        {
            throw new InvalidOperationException("Weekday edit did not register undo.");
        }

        await undo();
        await _inner.Received(1).UpdateDailyAsync(
            item.Id,
            Arg.Is<UpdateDailyArgs>(args => args.Weekdays == 1),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Delete_then_Edit_Undo_sequence_should_preserve_original_guid()
    {
        // Arrange
        var itemId = Guid.NewGuid();
        var originalItem = new HabitItem
        {
            Id = itemId,
            Title = "Original Name",
        };
        var editedItem = new HabitItem
        {
            Id = itemId,
            Title = "Edited Name",
        };

        // Mock item lookup to return our items when requested
        _inner.GetItemAsync(itemId, Arg.Any<CancellationToken>())
            .Returns(
                Task.FromResult<BoardItem?>(originalItem), // For the rename call
                Task.FromResult<BoardItem?>(editedItem)    // For the delete call
            );

        // Track registered callbacks
        Func<Task>? renameUndoCallback = null;
        Func<Task>? deleteUndoCallback = null;

        _undoService.RegisterUndo(Arg.Any<string>(), Arg.Any<Func<Task>>(), Arg.Any<Func<Task>>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<UndoReplayGroup>())
            .Returns(x =>
            {
                var desc = (string)x[0]!;
                var callback = (Func<Task>)x[1]!;
                if (desc.StartsWith("Rename", StringComparison.Ordinal))
                {
                    renameUndoCallback = callback;
                }
                else if (desc.StartsWith("Delete", StringComparison.Ordinal))
                {
                    deleteUndoCallback = callback;
                }
                return Guid.NewGuid();
            });

        // 1. Rename item from "Original Name" to "Edited Name"
        _inner.RenameItemAsync(BoardSection.Habit, itemId, "Edited Name", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(editedItem));

        await _undoableService.RenameItemAsync(BoardSection.Habit, itemId, "Edited Name");

        // 2. Delete item
        _inner.DeleteItemAsync(BoardSection.Habit, itemId, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(true));
        _inner.CreateItemAsync(BoardSection.Habit, "Edited Name", itemId, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem>(editedItem));

        await _undoableService.DeleteItemAsync(BoardSection.Habit, itemId);

        // Assert: We captured both callbacks
        renameUndoCallback.Should().NotBeNull();
        deleteUndoCallback.Should().NotBeNull();

        // 3. Simulate undoing delete first, which should recreate the item using its original Guid
        await deleteUndoCallback();

        // Verify that CreateItemAsync was called with the original itemId
        await _inner.Received(1).CreateItemAsync(
            BoardSection.Habit,
            "Edited Name",
            itemId,
            Arg.Any<CancellationToken>());

        // 4. Simulate undoing the edit, the rename, second. This should rename the restored item using the original Guid.
        await renameUndoCallback();

        // Verify that RenameItemAsync was called on the original itemId to restore the original name
        await _inner.Received(1).RenameItemAsync(
            BoardSection.Habit,
            itemId,
            "Original Name",
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task IncrementHabitPlusAsync_undo_should_perform_relative_decrement()
    {
        // Arrange
        var itemId = Guid.NewGuid();
        var initialItem = new HabitItem
        {
            Id = itemId,
            Title = "Habit",
            Counter = 3,
        };
        var itemAfterFirstIncrement = new HabitItem
        {
            Id = itemId,
            Title = "Habit",
            Counter = 4,
        };
        var itemAfterSecondIncrement = new HabitItem
        {
            Id = itemId,
            Title = "Habit",
            Counter = 5,
        };

        // Item lookup and Increment setup
        _inner.GetItemAsync(itemId, Arg.Any<CancellationToken>())
            .Returns(
                Task.FromResult<BoardItem?>(initialItem),                 // First find before increment
                Task.FromResult<BoardItem?>(itemAfterFirstIncrement),     // Find during second increment
                Task.FromResult<BoardItem?>(itemAfterSecondIncrement),    // Find during first undo execution
                Task.FromResult<BoardItem?>(itemAfterFirstIncrement)      // Find during second undo execution
            );

        _inner.IncrementHabitPlusAsync(itemId, Arg.Any<CancellationToken>())
            .Returns(
                Task.FromResult<HabitItem?>(itemAfterFirstIncrement),
                Task.FromResult<HabitItem?>(itemAfterSecondIncrement)
            );

        Func<Task>? firstUndoCallback = null;
        Func<Task>? secondUndoCallback = null;

        _undoService.RegisterUndo(Arg.Any<string>(), Arg.Any<Func<Task>>(), Arg.Any<Func<Task>>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<UndoReplayGroup>())
            .Returns(x =>
            {
                var callback = (Func<Task>)x[1]!;
                if (firstUndoCallback is null)
                {
                    firstUndoCallback = callback;
                }
                else
                {
                    secondUndoCallback ??= callback;
                }
                return Guid.NewGuid();
            });

        // 1. Perform first increment. Counter goes from 3 to 4
        await _undoableService.IncrementHabitPlusAsync(itemId);

        // 2. Perform second increment. Counter goes from 4 to 5
        await _undoableService.IncrementHabitPlusAsync(itemId);

        firstUndoCallback.Should().NotBeNull();
        secondUndoCallback.Should().NotBeNull();

        // 3. Simulate undoing the first increment first, out of order.
        // The current state is Counter = 5. Undoing first increment should decrement Counter to 4.
        await firstUndoCallback();

        await _inner.Received(1).UpdateHabitAsync(
            itemId,
            Arg.Is<UpdateHabitArgs>(args =>
                args != null
                && args.Title == "Habit"
                && args.Notes == null
                && args.Tags == null
                && args.TrackPlus
                && args.TrackMinus
                && args.ResetPeriod == HabitResetPeriod.Daily
                && args.Counter == 4
                && args.NegativeCounter == 0
                && args.ChecklistJson == null),
            Arg.Any<CancellationToken>());

        // 4. Simulate undoing the second increment.
        // The current state in this scenario is Counter = 4. Undoing second increment should decrement Counter to 3.
        await secondUndoCallback();

        await _inner.Received(1).UpdateHabitAsync(
            itemId,
            Arg.Is<UpdateHabitArgs>(args =>
                args != null
                && args.Title == "Habit"
                && args.Notes == null
                && args.Tags == null
                && args.TrackPlus
                && args.TrackMinus
                && args.ResetPeriod == HabitResetPeriod.Daily
                && args.Counter == 3
                && args.NegativeCounter == 0
                && args.ChecklistJson == null),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Checklist_flips_should_register_per_line_conflict_keys()
    {
        var itemId = Guid.NewGuid();
        var lineA = Guid.NewGuid();
        var lineB = Guid.NewGuid();

        var jsonBothUnchecked = DailyChecklistJson.Serialize(
        [
            new DailyChecklistItem(lineA, "A"),
            new DailyChecklistItem(lineB, "B"),
        ]);
        var jsonAChecked = DailyChecklistJson.Serialize(
        [
            new DailyChecklistItem(lineA, "A", IsDone: true),
            new DailyChecklistItem(lineB, "B"),
        ]);
        var jsonBothChecked = DailyChecklistJson.Serialize(
        [
            new DailyChecklistItem(lineA, "A", IsDone: true),
            new DailyChecklistItem(lineB, "B", IsDone: true),
        ]);

        var currentJson = jsonBothUnchecked;
        _inner.GetItemAsync(itemId, Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<BoardItem?>(new TodoItem
            {
                Id = itemId,
                Title = "Task",
                ChecklistJson = currentJson,
            }));
        _inner.UpdateTodoAsync(itemId, Arg.Any<UpdateTodoArgs>(), Arg.Any<CancellationToken>())
            .Returns(x =>
            {
                currentJson = ((UpdateTodoArgs)x[1]!).ChecklistJson;
                return Task.FromResult<BoardItem?>(new TodoItem
                {
                    Id = itemId,
                    Title = "Task",
                    ChecklistJson = currentJson,
                });
            });
        _undoService.IsUndoing.Returns(false);

        IReadOnlyCollection<string>? firstKeys = null;
        IReadOnlyCollection<string>? secondKeys = null;
        _undoService.RegisterUndo(Arg.Any<string>(), Arg.Any<Func<Task>>(), Arg.Any<Func<Task>>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<UndoReplayGroup>())
            .Returns(x =>
            {
                var keys = (IReadOnlyCollection<string>)x[3]!;
                if (firstKeys is null)
                {
                    firstKeys = keys;
                }
                else
                {
                    secondKeys ??= keys;
                }
                return Guid.NewGuid();
            });

        await _undoableService.UpdateTodoAsync(itemId, new UpdateTodoArgs("Task", null, null, jsonAChecked, null));
        await _undoableService.UpdateTodoAsync(itemId, new UpdateTodoArgs("Task", null, null, jsonBothChecked, null));

        firstKeys.Should().BeEquivalentTo($"item:{itemId:N}:checklist:{lineA:N}");
        secondKeys.Should().BeEquivalentTo($"item:{itemId:N}:checklist:{lineB:N}");
    }

    [Fact]
    public async Task Undo_older_subtask_check_should_only_uncheck_that_subtask()
    {
        var itemId = Guid.NewGuid();
        var lineA = Guid.NewGuid();
        var lineB = Guid.NewGuid();

        var jsonBothUnchecked = DailyChecklistJson.Serialize(
        [
            new DailyChecklistItem(lineA, "A"),
            new DailyChecklistItem(lineB, "B"),
        ]);
        var jsonAChecked = DailyChecklistJson.Serialize(
        [
            new DailyChecklistItem(lineA, "A", IsDone: true),
            new DailyChecklistItem(lineB, "B"),
        ]);
        var jsonBothChecked = DailyChecklistJson.Serialize(
        [
            new DailyChecklistItem(lineA, "A", IsDone: true),
            new DailyChecklistItem(lineB, "B", IsDone: true),
        ]);

        var currentJson = jsonBothUnchecked;
        _inner.GetItemAsync(itemId, Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<BoardItem?>(new TodoItem
            {
                Id = itemId,
                Title = "Task",
                ChecklistJson = currentJson,
            }));
        _inner.UpdateTodoAsync(itemId, Arg.Any<UpdateTodoArgs>(), Arg.Any<CancellationToken>())
            .Returns(x =>
            {
                currentJson = ((UpdateTodoArgs)x[1]!).ChecklistJson;
                return Task.FromResult<BoardItem?>(new TodoItem
                {
                    Id = itemId,
                    Title = "Task",
                    ChecklistJson = currentJson,
                });
            });

        var snackbar = Substitute.For<ISnackbar>();
        var settingsService = Substitute.For<INotificationSettingsService>();
        var notificationRules = Substitute.For<INotificationSettingsRules>();
        settingsService.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new NotificationSettings()));
        notificationRules.UndoVisibleStateDurationMs(Arg.Any<NotificationToastDuration>())
            .Returns(12_000);

        var recording = new RecordingUndoService(new UndoService(snackbar, settingsService, notificationRules, NullLogger<UndoService>.Instance));
        var undoableService = new UndoableBoardDataService(_inner, recording);

        await undoableService.UpdateTodoAsync(itemId, new UpdateTodoArgs("Task", null, null, jsonAChecked, null));
        await undoableService.UpdateTodoAsync(itemId, new UpdateTodoArgs("Task", null, null, jsonBothChecked, null));

        recording.RegisteredIds.Should().HaveCount(2);

        await recording.UndoAsync(recording.RegisteredIds[0]);

        var lines = DailyChecklistJson.Parse(currentJson);
        lines.Single(x => x.Id == lineA).IsDone.Should().BeFalse();
        lines.Single(x => x.Id == lineB).IsDone.Should().BeTrue();

        await recording.UndoAsync(recording.RegisteredIds[1]);

        lines = DailyChecklistJson.Parse(currentJson);
        lines.Single(x => x.Id == lineA).IsDone.Should().BeFalse();
        lines.Single(x => x.Id == lineB).IsDone.Should().BeFalse();
    }

    [Fact]
    public async Task Undo_daily_subtask_check_restores_done_on()
    {
        var itemId = Guid.NewGuid();
        var lineId = Guid.NewGuid();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var uncheckedJson = DailyChecklistJson.Serialize([new DailyChecklistItem(lineId, "A")]);
        var checkedJson = DailyChecklistJson.Serialize([new DailyChecklistItem(lineId, "A", IsDone: true, DoneOn: today)]);

        var currentJson = checkedJson;
        _inner.GetItemAsync(itemId, Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<BoardItem?>(new DailyItem
            {
                Id = itemId,
                Title = "Daily",
                ChecklistJson = currentJson,
            }));
        _inner.UpdateDailyAsync(itemId, Arg.Any<UpdateDailyArgs>(), Arg.Any<CancellationToken>())
            .Returns(x =>
            {
                currentJson = ((UpdateDailyArgs)x[1]!).ChecklistJson;
                return Task.FromResult<BoardItem?>(new DailyItem
                {
                    Id = itemId,
                    Title = "Daily",
                    ChecklistJson = currentJson,
                });
            });

        Func<Task>? undo = null;
        _undoService.RegisterUndo(Arg.Any<string>(), Arg.Any<Func<Task>>(), Arg.Any<Func<Task>>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<UndoReplayGroup>())
            .Returns(x =>
            {
                undo = (Func<Task>)x[1]!;
                return Guid.NewGuid();
            });

        await _undoableService.UpdateDailyAsync(itemId, new UpdateDailyArgs(
            "Daily", null, null, null, DailyRepeatType.Daily, 1, uncheckedJson, 0));

        undo.Should().NotBeNull();
        await undo();

        var row = DailyChecklistJson.Parse(currentJson).Should().ContainSingle().Subject;
        row.IsDone.Should().BeTrue();
        row.DoneOn.Should().Be(today);
    }

    private sealed class RecordingUndoService(UndoService inner) : IUndoService
    {
        public List<Guid> RegisteredIds { get; } = [];

        public bool CanUndo => inner.CanUndo;
        public bool CanRedo => inner.CanRedo;
        public bool IsUndoing => inner.IsUndoing;
        public string? LastActionDescription => inner.LastActionDescription;
        public string? LastRedoDescription => inner.LastRedoDescription;
        public IReadOnlyList<UndoHistoryEntry> UndoHistory => inner.UndoHistory;
        public IReadOnlyList<UndoHistoryEntry> RedoHistory => inner.RedoHistory;

        public event EventHandler? OnStateChanged
        {
            add => inner.OnStateChanged += value;
            remove => inner.OnStateChanged -= value;
        }

        public event EventHandler? OnUndoPerformed
        {
            add => inner.OnUndoPerformed += value;
            remove => inner.OnUndoPerformed -= value;
        }

        public event EventHandler? OnRedoPerformed
        {
            add => inner.OnRedoPerformed += value;
            remove => inner.OnRedoPerformed -= value;
        }

        public Guid RegisterUndo(string description, Func<Task> undoFunc)
        {
            var id = inner.RegisterUndo(description, undoFunc);
            RegisteredIds.Add(id);
            return id;
        }

        public Guid RegisterUndo(string description, Func<Task> undoFunc, IReadOnlyCollection<string> conflictKeys)
        {
            var id = inner.RegisterUndo(description, undoFunc, conflictKeys);
            RegisteredIds.Add(id);
            return id;
        }

        public Guid RegisterUndo(string description, Func<Task> undoFunc, Func<Task> redoFunc, IReadOnlyCollection<string> conflictKeys)
        {
            var id = inner.RegisterUndo(description, undoFunc, redoFunc, conflictKeys);
            RegisteredIds.Add(id);
            return id;
        }

        public Guid RegisterUndo(
            string description,
            Func<Task> undoFunc,
            Func<Task> redoFunc,
            IReadOnlyCollection<string> conflictKeys,
            UndoReplayGroup replayGroup)
        {
            var id = inner.RegisterUndo(description, undoFunc, redoFunc, conflictKeys, replayGroup);
            RegisteredIds.Add(id);
            return id;
        }

        public void AttachReplayHandler(Func<UndoReplayRecord, bool, CancellationToken, Task<bool>> handler)
        {
            inner.AttachReplayHandler(handler);
        }

        public IDisposable BeginBatch(string description) => inner.BeginBatch(description);
        public Task UndoAsync() => inner.UndoAsync();
        public Task UndoAsync(Guid actionId) => inner.UndoAsync(actionId);
        public Task RedoAsync() => inner.RedoAsync();
        public Task RedoAsync(Guid actionId) => inner.RedoAsync(actionId);
    }

    [Fact]
    public async Task IncrementHabitPlusAsync_concurrent_undos_should_decrement_relatively_to_correct_value()
    {
        // Arrange
        var itemId = Guid.NewGuid();
        var counter = 3;
        var title = "Habit";

        _inner.GetItemAsync(itemId, Arg.Any<CancellationToken>())
            .Returns(x =>
            {
                var item = new HabitItem
                {
                    Id = itemId,
                    Title = title,
                    Counter = counter,
                };
                return Task.FromResult<BoardItem?>(item);
            });

        _inner.IncrementHabitPlusAsync(itemId, Arg.Any<CancellationToken>())
            .Returns(x =>
            {
                counter++;
                var item = new HabitItem
                {
                    Id = itemId,
                    Title = title,
                    Counter = counter,
                };
                return Task.FromResult<HabitItem?>(item);
            });

        _inner.UpdateHabitAsync(
            itemId, Arg.Any<UpdateHabitArgs>(), Arg.Any<CancellationToken>())
            .Returns(x =>
            {
                var args = (UpdateHabitArgs)x[1]!;
                counter = args.Counter;
                var item = new HabitItem
                {
                    Id = itemId,
                    Title = title,
                    Counter = counter,
                };
                return Task.FromResult<BoardItem?>(item);
            });

        var snackbar = Substitute.For<ISnackbar>();
        var settingsService = Substitute.For<INotificationSettingsService>();
        var notificationRules = Substitute.For<INotificationSettingsRules>();
        settingsService.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new NotificationSettings()));
        notificationRules.UndoVisibleStateDurationMs(Arg.Any<NotificationToastDuration>())
            .Returns(12_000);

        var realUndoService = new UndoService(snackbar, settingsService, notificationRules, NullLogger<UndoService>.Instance);
        var undoableService = new UndoableBoardDataService(_inner, realUndoService);

        // Act
        // 1. Increment twice: from 3 to 4, then from 4 to 5
        await undoableService.IncrementHabitPlusAsync(itemId);
        await undoableService.IncrementHabitPlusAsync(itemId);

        counter.Should().Be(5);
        realUndoService.CanUndo.Should().BeTrue();

        // 2. Trigger both undos concurrently
        var task1 = realUndoService.UndoAsync();
        var task2 = realUndoService.UndoAsync();

        await Task.WhenAll(task1, task2);

        // Assert
        counter.Should().Be(3);
    }

    [Fact]
    public async Task TodoEdit_Undo_RestoresRepeatSettings()
    {
        var itemId = Guid.NewGuid();
        var originalDue = new DateOnly(2026, 3, 15);
        var current = new TodoItem
        {
            Id = itemId,
            Title = "Pay rent",
            TodoDueDate = originalDue,
            TodoRepeat = TodoRepeatType.Monthly,
            TodoRepeatInterval = 1,
            TodoRepeatAnchorDay = 15,
            TodoRepeatEndDate = new DateOnly(2027, 3, 15),
        };
        _inner.GetItemAsync(itemId, Arg.Any<CancellationToken>()).Returns(_ => Task.FromResult<BoardItem?>(current));
        _inner.UpdateTodoAsync(itemId, Arg.Any<UpdateTodoArgs>(), Arg.Any<CancellationToken>())
            .Returns(x =>
            {
                var a = (UpdateTodoArgs)x[1]!;
                current = current with
                {
                    Title = a.Title,
                    TodoDueDate = a.DueDate,
                    TodoRepeat = a.Repeat,
                    TodoRepeatInterval = a.RepeatInterval,
                    TodoRepeatAnchorDay = a.RepeatAnchorDay,
                    TodoRepeatEndDate = a.RepeatEndDate,
                };
                return Task.FromResult<BoardItem?>(current);
            });

        var snackbar = Substitute.For<ISnackbar>();
        var settingsService = Substitute.For<INotificationSettingsService>();
        var notificationRules = Substitute.For<INotificationSettingsRules>();
        settingsService.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new NotificationSettings()));
        notificationRules.UndoVisibleStateDurationMs(Arg.Any<NotificationToastDuration>())
            .Returns(12_000);
        using var realUndoService = new UndoService(snackbar, settingsService, notificationRules, NullLogger<UndoService>.Instance);
        var undoable = new UndoableBoardDataService(_inner, realUndoService);
        var updatedArgs = new UpdateTodoArgs(
            current.Title,
            current.Notes,
            current.Tags,
            current.ChecklistJson,
            new DateOnly(2026, 3, 20),
            Repeat: TodoRepeatType.Weekly,
            RepeatInterval: 2,
            RepeatEndDate: null,
            RepeatAnchorDay: null);

        await undoable.UpdateTodoAsync(itemId, updatedArgs);
        current.TodoRepeat.Should().Be(TodoRepeatType.Weekly);
        current.TodoRepeatInterval.Should().Be(2);

        await realUndoService.UndoAsync();

        current.TodoDueDate.Should().Be(originalDue);
        current.TodoRepeat.Should().Be(TodoRepeatType.Monthly);
        current.TodoRepeatInterval.Should().Be(1);
        current.TodoRepeatAnchorDay.Should().Be(15);
        current.TodoRepeatEndDate.Should().Be(new DateOnly(2027, 3, 15));
    }

    [Fact]
    public async Task Checklist_text_edit_and_reorder_should_register_undo_and_restore()
    {
        var itemId = Guid.NewGuid();
        var lineA = Guid.NewGuid();
        var lineB = Guid.NewGuid();
        var initialJson = DailyChecklistJson.Serialize(
        [
            new DailyChecklistItem(lineA, "First"),
            new DailyChecklistItem(lineB, "Second"),
        ]);
        var renamedAndReorderedJson = DailyChecklistJson.Serialize(
        [
            new DailyChecklistItem(lineB, "Second"),
            new DailyChecklistItem(lineA, "First edited"),
        ]);

        var current = new TodoItem { Id = itemId, Title = "Task", ChecklistJson = initialJson };
        _inner.GetItemAsync(itemId, Arg.Any<CancellationToken>()).Returns(_ => Task.FromResult<BoardItem?>(current));
        _inner.UpdateTodoAsync(itemId, Arg.Any<UpdateTodoArgs>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var args = call.ArgAt<UpdateTodoArgs>(1);
                current = current with { ChecklistJson = args.ChecklistJson };
                return Task.FromResult<BoardItem?>(current);
            });

        using var realUndo = CreateRealUndoService();
        var undoable = new UndoableBoardDataService(_inner, realUndo);

        await undoable.UpdateTodoAsync(itemId, UpdateTodoArgs.From(current) with { ChecklistJson = renamedAndReorderedJson });
        realUndo.CanUndo.Should().BeTrue();

        await realUndo.UndoAsync();
        var restored = DailyChecklistJson.Parse(current.ChecklistJson);
        restored.Select(x => (x.Id, x.Text)).Should().Equal((lineA, "First"), (lineB, "Second"));

        await realUndo.RedoAsync();
        var redone = DailyChecklistJson.Parse(current.ChecklistJson);
        redone.Select(x => (x.Id, x.Text)).Should().Equal((lineB, "Second"), (lineA, "First edited"));
    }

    [Fact]
    public async Task Subtask_redo_should_preserve_disjoint_title_and_sort_order_edits()
    {
        var itemId = Guid.NewGuid();
        var lineA = Guid.NewGuid();
        var uncheckedJson = DailyChecklistJson.Serialize([new DailyChecklistItem(lineA, "Step 1")]);
        var checkedJson = DailyChecklistJson.Serialize([new DailyChecklistItem(lineA, "Step 1", IsDone: true)]);

        var current = new TodoItem { Id = itemId, Title = "Original", SortOrder = 1.0, ChecklistJson = uncheckedJson };
        _inner.GetItemAsync(itemId, Arg.Any<CancellationToken>()).Returns(_ => Task.FromResult<BoardItem?>(current));
        _inner.UpdateTodoAsync(itemId, Arg.Any<UpdateTodoArgs>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var args = call.ArgAt<UpdateTodoArgs>(1);
                current = current with
                {
                    Title = args.Title,
                    ChecklistJson = args.ChecklistJson,
                    SortOrder = args.SortOrder ?? current.SortOrder
                };
                return Task.FromResult<BoardItem?>(current);
            });

        using var realUndo = CreateRealUndoService();
        var recording = new RecordingUndoService(realUndo);
        var undoable = new UndoableBoardDataService(_inner, recording);

        await undoable.UpdateTodoAsync(itemId, UpdateTodoArgs.From(current) with { ChecklistJson = checkedJson });
        await undoable.UpdateTodoAsync(itemId, UpdateTodoArgs.From(current) with { Title = "Renamed", SortOrder = 5.0 });

        await recording.UndoAsync(recording.RegisteredIds[0]);
        DailyChecklistJson.Parse(current.ChecklistJson).Single().IsDone.Should().BeFalse();
        current.Title.Should().Be("Renamed");
        current.SortOrder.Should().Be(5.0);

        await realUndo.RedoAsync();
        DailyChecklistJson.Parse(current.ChecklistJson).Single().IsDone.Should().BeTrue();
        current.Title.Should().Be("Renamed");
        current.SortOrder.Should().Be(5.0);
    }

    [Fact]
    public async Task PostponeDailyAsync_and_SkipDailyForDateAsync_should_register_undo_and_restore_occurrence_state()
    {
        var itemId = Guid.NewGuid();
        var today = new DateOnly(2026, 12, 9);
        var tomorrow = today.AddDays(1);
        var current = new DailyItem { Id = itemId, Title = "Stretch", SortOrder = 1.0 };

        _inner.GetItemAsync(itemId, Arg.Any<CancellationToken>()).Returns(_ => Task.FromResult<BoardItem?>(current));
        _inner.PostponeDailyAsync(itemId, tomorrow, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                current = current with { DailyPostponedFrom = today, DailyPostponedUntil = tomorrow, IsCompleted = false };
                return Task.FromResult<DailyItem?>(current);
            });
        _inner.SkipDailyForDateAsync(itemId, today, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                current = current with { DailySkippedOn = today, IsCompleted = false };
                return Task.FromResult<DailyItem?>(current);
            });
        _inner.UpdateDailyAsync(itemId, Arg.Any<UpdateDailyArgs>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var args = call.ArgAt<UpdateDailyArgs>(1);
                if (args.RestoreOccurrenceState)
                {
                    current = current with
                    {
                        DailyPostponedUntil = args.PostponedUntil,
                        DailyPostponedFrom = args.PostponedFrom,
                        DailySkippedOn = args.SkippedOn
                    };
                }
                return Task.FromResult<BoardItem?>(current);
            });

        using var realUndo = CreateRealUndoService();
        var undoable = new UndoableBoardDataService(_inner, realUndo);

        await undoable.PostponeDailyAsync(itemId, tomorrow);
        current.DailyPostponedUntil.Should().Be(tomorrow);

        await realUndo.UndoAsync();
        current.DailyPostponedUntil.Should().BeNull();
        current.DailyPostponedFrom.Should().BeNull();

        await realUndo.RedoAsync();
        current.DailyPostponedUntil.Should().Be(tomorrow);

        await realUndo.UndoAsync();
        await undoable.SkipDailyForDateAsync(itemId, today);
        current.DailySkippedOn.Should().Be(today);

        await realUndo.UndoAsync();
        current.DailySkippedOn.Should().BeNull();

        await realUndo.RedoAsync();
        current.DailySkippedOn.Should().Be(today);
    }

    [Fact]
    public async Task CompleteDailyAsync_should_register_undo_and_redo()
    {
        var itemId = Guid.NewGuid();
        var today = new DateOnly(2026, 12, 9);
        var current = new DailyItem { Id = itemId, Title = "Journal", IsCompleted = false };

        _inner.CompleteDailyAsync(itemId, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                current = current with { IsCompleted = true, DailyLastCompletedOn = today };
                return Task.FromResult<DailyItem?>(current);
            });
        _inner.ToggleItemAsync(BoardSection.Daily, itemId, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                var next = !current.IsCompleted;
                current = current with { IsCompleted = next, DailyLastCompletedOn = next ? today : null };
                return Task.FromResult<BoardItem?>(current);
            });

        using var realUndo = CreateRealUndoService();
        var undoable = new UndoableBoardDataService(_inner, realUndo);

        await undoable.CompleteDailyAsync(itemId);
        current.IsCompleted.Should().BeTrue();

        await realUndo.UndoAsync();
        current.IsCompleted.Should().BeFalse();

        await realUndo.RedoAsync();
        current.IsCompleted.Should().BeTrue();
    }

    private static UndoService CreateRealUndoService()
    {
        var snackbar = Substitute.For<ISnackbar>();
        var settingsService = Substitute.For<INotificationSettingsService>();
        var notificationRules = Substitute.For<INotificationSettingsRules>();
        settingsService.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new NotificationSettings()));
        notificationRules.UndoVisibleStateDurationMs(Arg.Any<NotificationToastDuration>())
            .Returns(12_000);
        return new UndoService(snackbar, settingsService, notificationRules, NullLogger<UndoService>.Instance);
    }
}
