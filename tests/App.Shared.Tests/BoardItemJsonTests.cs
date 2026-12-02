using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using FluentAssertions;

namespace App.Shared.Tests;

/// <summary>
///     The item split changed the in-memory model, not the wire shape. These tests pin the
///     compatibility promises: old flat payloads still import, and new payloads keep the
///     property names old clients read.
/// </summary>
public sealed class BoardItemJsonTests
{
    [Fact]
    public void LegacyPascalCaseExportItem_ImportsThroughTheWrapperSection()
    {
        const string json = """
        {
          "ExportedAtUtc": "2024-01-08T00:00:00+00:00",
          "Items": [
            {
              "Section": 2,
              "Item": {
                "Id": "11111111-1111-1111-1111-111111111111",
                "Title": "Milk",
                "IsCompleted": true,
                "Counter": 0,
                "TrackPlus": true,
                "TrackMinus": true,
                "ResetPeriod": 0,
                "DailyRepeat": 0,
                "DailyRepeatInterval": 1,
                "TodoDueDate": "2024-01-09",
                "DailyWeekdays": 0
              }
            }
          ],
          "Events": []
        }
        """;

        var dto = JsonSerializer.Deserialize<UserDataExportDto>(json, JsonDefaults.Api);

        dto.Should().NotBeNull();
        var item = dto.Items.Should().ContainSingle().Subject.Item;
        item.Should().BeOfType<TodoItem>();
        var todo = (TodoItem)item;
        todo.Title.Should().Be("Milk");
        todo.IsCompleted.Should().BeTrue();
        todo.TodoDueDate.Should().Be(new DateOnly(2024, 1, 9));
    }

    [Fact]
    public void LegacyCamelCaseSnapshot_WithoutPerItemSection_Deserializes()
    {
        const string json = """
        {
          "habits": [
            { "id": "11111111-1111-1111-1111-111111111111", "title": "Read", "counter": 4, "targetCount": 8, "resetPeriod": 1 }
          ],
          "dailies": [
            { "id": "22222222-2222-2222-2222-222222222222", "title": "Water", "isCompleted": true, "counter": 3, "dailyRepeat": 2 }
          ],
          "todos": [
            { "id": "33333333-3333-3333-3333-333333333333", "title": "Milk", "todoDueDate": "2024-01-09" }
          ]
        }
        """;

        var snapshot = JsonSerializer.Deserialize<BoardSnapshot>(json, JsonDefaults.Api);

        snapshot.Should().NotBeNull();
        snapshot.Habits.Should().ContainSingle().Which.Counter.Should().Be(4);
        snapshot.Habits[0].TargetCount.Should().Be(8);
        snapshot.Dailies.Should().ContainSingle().Which.IsCompleted.Should().BeTrue();
        snapshot.Dailies[0].DailyRepeat.Should().Be(DailyRepeatType.Monthly);
        snapshot.Todos.Should().ContainSingle().Which.TodoDueDate.Should().Be(new DateOnly(2024, 1, 9));
    }

    [Fact]
    public void LegacyDeltaItem_UsesTheWrapperSection()
    {
        const string json = """
        {
          "items": [
            {
              "section": 0,
              "item": { "id": "11111111-1111-1111-1111-111111111111", "title": "Read", "counter": 2, "negativeCounter": 1 }
            }
          ],
          "deletedItemIds": [],
          "nextCursor": "2024-01-08T00:00:00Z"
        }
        """;

        var delta = JsonSerializer.Deserialize<BoardSyncDelta>(json, JsonDefaults.Api);

        delta.Should().NotBeNull();
        var item = delta.Items.Should().ContainSingle().Subject.Item;
        item.Should().BeOfType<HabitItem>();
        ((HabitItem)item).Counter.Should().Be(2);
    }

    [Fact]
    public void NewPayload_RoundTripsTheConcreteType()
    {
        var original = new DailyItem
        {
            Id = Guid.NewGuid(),
            Title = "Water",
            Notes = "two liters",
            Tags = "health",
            IsCompleted = true,
            Counter = 5,
            DailyStartDate = new DateOnly(2024, 1, 1),
            DailyRepeat = DailyRepeatType.Weekly,
            DailyRepeatInterval = 2,
            DailyWeekdays = 65,
            DailyLastCompletedOn = new DateOnly(2024, 2, 1)
        };
        var snapshot = new BoardSnapshot([], [original], []);

        var json = JsonSerializer.Serialize(snapshot, JsonDefaults.Api);
        var back = JsonSerializer.Deserialize<BoardSnapshot>(json, JsonDefaults.Api);

        back.Should().NotBeNull();
        back.Dailies.Should().ContainSingle().Which.Should().Be(original);
    }

    [Fact]
    public void Habit_Weekdays_And_Goal_RoundTrip()
    {
        var original = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Read",
            HabitWeekdays = DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday),
            TargetCount = 3,
            ResetPeriod = HabitResetPeriod.Weekly
        };
        var snapshot = new BoardSnapshot([original], [], []);

        var json = JsonSerializer.Serialize(snapshot, JsonDefaults.Api);
        var back = JsonSerializer.Deserialize<BoardSnapshot>(json, JsonDefaults.Api);

        back.Should().NotBeNull();
        back.Habits.Should().ContainSingle().Which.Should().Be(original);
        json.Should().Contain("\"habitWeekdays\":42");
    }

    [Fact]
    public void Priority_RoundTripsAndDefaultsToNone()
    {
        var original = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "File taxes",
            Priority = BoardPriority.Urgent
        };
        var snapshot = new BoardSnapshot([], [], [original]);

        var json = JsonSerializer.Serialize(snapshot, JsonDefaults.Api);
        var back = JsonSerializer.Deserialize<BoardSnapshot>(json, JsonDefaults.Api);

        back.Should().NotBeNull();
        back.Todos.Should().ContainSingle().Which.Priority.Should().Be(BoardPriority.Urgent);
        json.Should().Contain("\"priority\":4");

        // Payloads written before the field existed must still read.
        var legacy = JsonSerializer.Deserialize<BoardSnapshot>(
            """{ "habits": [ { "id": "11111111-1111-1111-1111-111111111111", "title": "Read" } ], "dailies": [], "todos": [] }""",
            JsonDefaults.Api);

        legacy.Should().NotBeNull();
        legacy.Habits.Should().ContainSingle().Which.Priority.Should().Be(BoardPriority.None);
    }

    [Fact]
    public void Todo_Repeat_RoundTrips()
    {
        var original = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Pay rent",
            TodoDueDate = new DateOnly(2026, 12, 1),
            TodoRepeat = TodoRepeatType.Monthly,
            TodoRepeatInterval = 2,
            TodoRepeatAnchorDay = 31,
            TodoRepeatEndDate = new DateOnly(2027, 12, 1),
            IsCompleted = true,
            TodoLastCompletedOn = new DateOnly(2026, 12, 1)
        };
        var snapshot = new BoardSnapshot([], [], [original]);

        var json = JsonSerializer.Serialize(snapshot, JsonDefaults.Api);
        var back = JsonSerializer.Deserialize<BoardSnapshot>(json, JsonDefaults.Api);

        back.Should().NotBeNull();
        back.Todos.Should().ContainSingle().Which.Should().Be(original);
        json.Should().Contain("\"todoRepeat\":3");
        json.Should().Contain("\"todoRepeatInterval\":2");
    }

    [Fact]
    public void LegacyTodo_WithoutRepeatFields_DefaultsToNoRepeat()
    {
        const string json = """
        {
          "habits": [],
          "dailies": [],
          "todos": [
            { "id": "33333333-3333-3333-3333-333333333333", "title": "Milk", "todoDueDate": "2024-01-09" }
          ]
        }
        """;

        var snapshot = JsonSerializer.Deserialize<BoardSnapshot>(json, JsonDefaults.Api)
                       ?? throw new InvalidOperationException("Snapshot did not deserialize.");

        var todo = snapshot.Todos.Should().ContainSingle().Subject;
        todo.TodoRepeat.Should().Be(TodoRepeatType.None);
        todo.TodoRepeatInterval.Should().Be(1);
        todo.TodoRepeatAnchorDay.Should().BeNull();
        todo.TodoRepeatEndDate.Should().BeNull();
        todo.TodoLastCompletedOn.Should().BeNull();
    }

    [Fact]
    public void StandaloneItem_RoundTripsTheSectionDiscriminator()
    {
        var original = new HabitItem { Id = Guid.NewGuid(), Title = "Read", Counter = 3 };

        var json = JsonSerializer.Serialize<BoardItem>(original, JsonDefaults.Api);
        var back = JsonSerializer.Deserialize<BoardItem>(json, JsonDefaults.Api);

        json.Should().Contain("\"section\":0");
        back.Should().Be(original);
    }

    [Fact]
    public void Export_WritesTheWrapperWithPascalCaseNames()
    {
        var dto = new UserDataExportDto(
            DateTimeOffset.UtcNow,
            [new BoardSyncItem(BoardSection.Todo, new TodoItem { Id = Guid.NewGuid(), Title = "Milk" })],
            []);

        var json = SharedExportJson.Serialize(dto);

        json.Should().Contain("\"Items\"");
        json.Should().Contain("\"Section\"");
        json.Should().Contain("\"Item\"");
        json.Should().NotContain("\"item\":");
    }
}
