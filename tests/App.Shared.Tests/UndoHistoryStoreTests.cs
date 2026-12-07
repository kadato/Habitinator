using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

namespace App.Shared.Tests;

public sealed class UndoHistoryStoreTests
{
    private static readonly Guid ItemId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly MemorySettingsStore _local = new();
    private readonly TestSession _session = new() { Email = "first@example.com" };
    private readonly UndoHistoryStore _store;

    public UndoHistoryStoreTests()
    {
        _store = new UndoHistoryStore(_local, _session, NullLogger<UndoHistoryStore>.Instance);
    }

    [Fact]
    public void Save_and_load_preserves_item_types_and_fields()
    {
        var habitBefore = new HabitItem
        {
            Id = ItemId,
            Title = "Run",
            Notes = "Outside",
            Tags = "health",
            Counter = 2,
            TargetCount = 3,
            HabitWeekdays = 5,
        };
        var habitAfter = habitBefore with { Counter = 3 };
        var todo = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Read",
            IsCompleted = true,
            TodoDueDate = new DateOnly(2026, 12, 2),
        };
        var group = new UndoReplayGroup("Edit Run", [
            new UndoReplayRecord(ItemId, BoardSection.Habit, habitBefore, habitAfter),
            new UndoReplayRecord(todo.Id, BoardSection.Todo, todo with { IsCompleted = false }, todo),
        ]);

        _store.Save([group]);
        var loaded = _store.Load();

        loaded.Should().ContainSingle();
        loaded[0].Description.Should().Be("Edit Run");
        loaded[0].Records.Should().HaveCount(2);
        loaded[0].Records[0].Before.Should().Be(habitBefore);
        loaded[0].Records[0].After.Should().Be(habitAfter);
        loaded[0].Records[1].After.Should().Be(todo);
    }

    [Fact]
    public void Separate_users_have_separate_histories()
    {
        var group = Group("First");
        _store.Save([group]);

        _session.Email = "second@example.com";
        _store.Load().Should().BeEmpty();

        _session.Email = "first@example.com";
        _store.Load().Select(g => g.Description).Should().Equal("First");
    }

    [Fact]
    public void Save_keeps_only_the_newest_groups()
    {
        var groups = Enumerable.Range(0, 25)
            .Select(i => Group($"Change {i}"))
            .ToList();

        _store.Save(groups);
        var loaded = _store.Load();

        loaded.Should().HaveCount(20);
        loaded[0].Description.Should().Be("Change 5");
        loaded[^1].Description.Should().Be("Change 24");
    }

    [Fact]
    public void Clear_empties_the_current_users_history()
    {
        _store.Save([Group("First")]);

        _store.Clear();

        _store.Load().Should().BeEmpty();
    }

    private static UndoReplayGroup Group(string description) =>
        new(description, [
            new UndoReplayRecord(
                ItemId,
                BoardSection.Habit,
                new HabitItem { Id = ItemId, Title = "Run" },
                new HabitItem { Id = ItemId, Title = "Run", Counter = 1 })
        ]);

    private sealed class MemorySettingsStore : ILocalSettingsStore
    {
        private readonly Dictionary<string, string> _values = [with(StringComparer.Ordinal)];

        public string? Read(string key, string? defaultValue = null) =>
            _values.TryGetValue(key, out var value) ? value : defaultValue;

        public void Write(string key, string value) => _values[key] = value;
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
    }
}
