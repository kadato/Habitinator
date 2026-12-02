using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

using MudBlazor;

using NSubstitute;

namespace App.Shared.Tests;

/// <summary>Undo entries that are restored from the local store after a reload.</summary>
public sealed class UndoPersistenceTests
{
    private static readonly Guid ItemId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly ISnackbar _snackbar = Substitute.For<ISnackbar>();
    private readonly FakeHistoryStore _store = new();

    public UndoPersistenceTests()
    {
        var settings = Substitute.For<INotificationSettingsService>();
        settings.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(new NotificationSettings()));
        var rules = Substitute.For<INotificationSettingsRules>();
        rules.UndoVisibleStateDurationMs(Arg.Any<NotificationToastDuration>()).Returns(12_000);
        rules.VisibleStateDurationMs(Arg.Any<NotificationToastDuration>()).Returns(5_000);
        _settings = settings;
        _rules = rules;
    }

    private readonly INotificationSettingsService _settings;
    private readonly INotificationSettingsRules _rules;

    [Fact]
    public async Task Persisted_group_undoes_through_the_replay_handler()
    {
        var after = new TodoItem { Id = ItemId, Title = "Read", IsCompleted = true };
        var before = after with { IsCompleted = false };
        _store.Groups = [Group("Complete Read", BoardSection.Todo, before, after)];
        var replayed = new List<(UndoReplayRecord Record, bool Redo)>();
        var service = CreateService((record, redo, _) =>
        {
            replayed.Add((record, redo));
            return Task.FromResult(true);
        });

        service.CanUndo.Should().BeTrue();
        service.UndoHistory.Should().ContainSingle().Which.Description.Should().Be("Complete Read");

        await service.UndoAsync();

        replayed.Should().ContainSingle();
        replayed[0].Redo.Should().BeFalse();
        replayed[0].Record.Should().Be(new UndoReplayRecord(ItemId, BoardSection.Todo, before, after));
        service.CanUndo.Should().BeFalse();
        service.CanRedo.Should().BeTrue();
        _store.Groups.Should().BeEmpty();
    }

    [Fact]
    public async Task New_actions_are_saved_after_the_restored_history()
    {
        var restored = Group("Old", BoardSection.Habit, Habit("Run"), Habit("Run") with { Counter = 1 });
        _store.Groups = [restored];
        var service = CreateService((_, _, _) => Task.FromResult(true));

        var newGroup = Group("New", BoardSection.Habit, Habit("Write"), Habit("Write") with { Counter = 1 });
        service.RegisterUndo(
            "New",
            () => Task.CompletedTask,
            () => Task.CompletedTask,
            [],
            newGroup);

        _store.Groups.Select(g => g.Description).Should().Equal("Old", "New");

        await service.UndoAsync();
        _store.Groups.Select(g => g.Description).Should().Equal("Old");
    }

    [Fact]
    public async Task A_stale_persisted_entry_is_dropped_instead_of_applied()
    {
        _store.Groups = [Group("Complete Read", BoardSection.Todo, Todo(false), Todo(true))];
        var replayed = 0;
        var service = CreateService((_, _, _) =>
        {
            replayed++;
            return Task.FromResult(false);
        });

        await service.UndoAsync();

        replayed.Should().Be(1);
        service.CanUndo.Should().BeFalse();
        service.CanRedo.Should().BeFalse();
        _store.Groups.Should().BeEmpty();
    }

    [Fact]
    public async Task Redo_of_a_restored_group_calls_the_handler_forward()
    {
        _store.Groups = [Group("Complete Read", BoardSection.Todo, Todo(false), Todo(true))];
        var replayed = new List<(UndoReplayRecord Record, bool Redo)>();
        var service = CreateService((record, redo, _) =>
        {
            replayed.Add((record, redo));
            return Task.FromResult(true);
        });

        await service.UndoAsync();
        await service.RedoAsync();

        replayed.Should().HaveCount(2);
        replayed[0].Redo.Should().BeFalse();
        replayed[1].Redo.Should().BeTrue();
        service.CanUndo.Should().BeTrue();
        service.CanRedo.Should().BeFalse();
    }

    [Fact]
    public void A_session_change_reloads_the_history_for_the_new_account()
    {
        var session = new TestSession { Email = "first@example.com" };
        _store.Groups = [Group("First account", BoardSection.Habit, Habit("Run"), Habit("Run") with { Counter = 1 })];
        var service = new UndoService(
            _snackbar,
            _settings,
            _rules,
            NullLogger<UndoService>.Instance,
            _store,
            session);
        service.AttachReplayHandler((_, _, _) => Task.FromResult(true));

        service.UndoHistory.Select(e => e.Description).Should().Equal("First account");

        _store.Groups = [Group("Second account", BoardSection.Habit, Habit("Write"), Habit("Write") with { Counter = 1 })];
        session.Email = "second@example.com";
        session.RaiseChanged();

        service.UndoHistory.Select(e => e.Description).Should().Equal("Second account");
        service.CanRedo.Should().BeFalse();
    }

    private UndoService CreateService(
        Func<UndoReplayRecord, bool, CancellationToken, Task<bool>> handler)
    {
        var service = new UndoService(
            _snackbar,
            _settings,
            _rules,
            NullLogger<UndoService>.Instance,
            _store);
        service.AttachReplayHandler(handler);
        return service;
    }

    private static UndoReplayGroup Group(
        string description,
        BoardSection section,
        BoardItem before,
        BoardItem after) =>
        new(description, [new UndoReplayRecord(before.Id, section, before, after)]);

    private static HabitItem Habit(string title) => new()
    {
        Id = ItemId,
        Title = title,
    };

    private static TodoItem Todo(bool completed) => new()
    {
        Id = ItemId,
        Title = "Read",
        IsCompleted = completed,
    };

    private sealed class FakeHistoryStore : IUndoHistoryStore
    {
        public List<UndoReplayGroup> Groups { get; set; } = [];

        public IReadOnlyList<UndoReplayGroup> Load() => Groups;

        public void Save(IReadOnlyList<UndoReplayGroup> groups) => Groups = [.. groups];

        public void Clear() => Groups = [];
    }

    private sealed class TestSession : IClientSessionProvider
    {
        private EventHandler? _changed;

        public bool IsLoggedIn { get; set; } = true;
        public string? Email { get; set; }

        public event EventHandler? Changed
        {
            add => _changed += value;
            remove => _changed -= value;
        }

        public void RaiseChanged() => _changed?.Invoke(this, EventArgs.Empty);
    }
}
