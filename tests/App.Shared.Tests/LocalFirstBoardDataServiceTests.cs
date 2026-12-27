using System.Net;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;
using App.Shared.RCL.Services.Remote;

using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

namespace App.Shared.Tests;

public sealed class LocalFirstBoardDataServiceTests
{
    [Fact]
    public async Task CreateItemAsync_IsVisibleInSnapshotWithoutNetwork()
    {
        var harness = new Harness();
        var item = await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", cancellationToken: CancellationToken.None);

        var snapshot = await harness.Board.GetSnapshotAsync(CancellationToken.None);

        snapshot.Habits.Should().ContainSingle(x => x.Id == item.Id && x.Title == "Read");
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().ContainSingle();
    }

    [Fact]
    public async Task MoveItemAsync_ConvertsInPlaceAndQueuesOneMove()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var item = await harness.Board.CreateItemAsync(BoardSection.Todo, "Pay rent", cancellationToken: ct);
        await harness.Board.UpdateTodoAsync(
            item.Id,
            new UpdateTodoArgs("Pay rent", "Landlord", "home", null, new DateOnly(2026, 12, 5), Repeat: TodoRepeatType.Monthly),
            ct);

        var moved = Assert.IsType<DailyItem>(await harness.Board.MoveItemAsync(BoardSection.Todo, BoardSection.Daily, item.Id, ct));

        moved.Id.Should().Be(item.Id);
        moved.Title.Should().Be("Pay rent");
        moved.Notes.Should().Be("Landlord");
        moved.Tags.Should().Be("home");
        moved.DailyStartDate.Should().BeNull();
        moved.DailyRepeat.Should().Be(DailyRepeatType.Daily);
        moved.IsCompleted.Should().BeFalse();
        var snapshot = await harness.Board.GetSnapshotAsync(ct);
        snapshot.Dailies.Should().ContainSingle(x => x.Id == item.Id);
        snapshot.Todos.Should().BeEmpty();

        var move = (await harness.Store.ListOutboxAsync(Harness.UserKey))
            .Should().ContainSingle(x => x.Kind == BoardOutboxOperationKind.Move).Subject;
        var payload = SharedJson.Deserialize<MoveOutboxPayload>(move.PayloadJson);
        payload.Should().NotBeNull();
        payload.Section.Should().Be(BoardSection.Todo);
        payload.TargetSection.Should().Be(BoardSection.Daily);
    }

    [Fact]
    public async Task ToggleTodoAsync_WorksOfflineAndQueuesOutbox()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var item = await harness.Board.CreateItemAsync(BoardSection.Todo, "Buy milk", cancellationToken: ct);

        var toggled = await harness.Board.ToggleItemAsync(BoardSection.Todo, item.Id, ct);

        var todo = Assert.IsType<TodoItem>(toggled);
        todo.IsCompleted.Should().BeTrue();
        var snapshot = await harness.Board.GetSnapshotAsync(ct);
        snapshot.Todos.Should().ContainSingle(x => x.Id == item.Id && x.IsCompleted);
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().HaveCount(2);
    }

    [Fact]
    public async Task UpdateTodoAsync_StoresTheRepeatRule()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var due = new DateOnly(2026, 12, 1);
        var end = new DateOnly(2027, 12, 1);
        var item = await harness.Board.CreateItemAsync(BoardSection.Todo, "Pay rent", cancellationToken: ct);

        await harness.Board.UpdateTodoAsync(
            item.Id,
            new UpdateTodoArgs("Pay rent", null, null, null, due, Repeat: TodoRepeatType.Monthly, RepeatInterval: 2, RepeatEndDate: end, RepeatAnchorDay: 31),
            ct);

        var todo = (await harness.Board.GetSnapshotAsync(ct)).Todos.Should().ContainSingle().Subject;
        todo.TodoDueDate.Should().Be(due);
        todo.TodoRepeat.Should().Be(TodoRepeatType.Monthly);
        todo.TodoRepeatInterval.Should().Be(2);
        todo.TodoRepeatAnchorDay.Should().Be(31);
        todo.TodoRepeatEndDate.Should().Be(end);
    }

    [Fact]
    public async Task UpdateTodoAsync_ClearingTheDueDate_ClearsTheRepeat()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var item = await harness.Board.CreateItemAsync(BoardSection.Todo, "Pay rent", cancellationToken: ct);

        await harness.Board.UpdateTodoAsync(
            item.Id,
            new UpdateTodoArgs("Pay rent", null, null, null, new DateOnly(2026, 12, 1), Repeat: TodoRepeatType.Daily),
            ct);
        await harness.Board.UpdateTodoAsync(
            item.Id,
            new UpdateTodoArgs("Pay rent", null, null, null, null, Repeat: TodoRepeatType.Daily),
            ct);

        var todo = (await harness.Board.GetSnapshotAsync(ct)).Todos.Should().ContainSingle().Subject;
        todo.TodoDueDate.Should().BeNull();
        todo.TodoRepeat.Should().Be(TodoRepeatType.None);
        todo.TodoRepeatEndDate.Should().BeNull();
    }

    [Fact]
    public async Task ToggleTodoAsync_SetsTheCompletionDayAndReopensOnTheNextOccurrence()
    {
        var day = new TestUserDayService { Today = new DateOnly(2026, 12, 1) };
        var harness = new Harness(userDay: day);
        var ct = CancellationToken.None;
        var item = await harness.Board.CreateItemAsync(BoardSection.Todo, "Water plants", cancellationToken: ct);
        await harness.Board.UpdateTodoAsync(
            item.Id,
            new UpdateTodoArgs("Water plants", null, null, null, day.Today, Repeat: TodoRepeatType.Daily),
            ct);

        var completed = (TodoItem?)await harness.Board.ToggleItemAsync(BoardSection.Todo, item.Id, ct);

        completed.Should().NotBeNull();
        completed.IsCompleted.Should().BeTrue();
        completed.TodoLastCompletedOn.Should().Be(day.Today);

        var stored = await harness.Store.FindItemAsync(Harness.UserKey, item.Id, ct);
        stored!.IsCompleted.Should().BeTrue();
        stored.TodoRepeat.Should().Be(TodoRepeatType.Daily);
        stored.TodoDueDate.Should().Be(day.Today);
        stored.TodoLastCompletedOn.Should().Be(day.Today);

        day.Today = day.Today.AddDays(1);
        var reopened = (await harness.Board.GetSnapshotAsync(ct)).Todos.Should().ContainSingle().Subject;
        reopened.IsCompleted.Should().BeFalse();
        reopened.TodoDueDate.Should().Be(day.Today);
        reopened.TodoLastCompletedOn.Should().BeNull();
    }

    [Fact]
    public async Task ToggleTodoAsync_AdvancesAStaleCompletedRepeatBeforeCompleting()
    {
        var day = new TestUserDayService { Today = new DateOnly(2026, 12, 1) };
        var harness = new Harness(userDay: day);
        var ct = CancellationToken.None;
        var item = await harness.Board.CreateItemAsync(BoardSection.Todo, "Water plants", cancellationToken: ct);
        await harness.Board.UpdateTodoAsync(
            item.Id,
            new UpdateTodoArgs("Water plants", null, null, null, day.Today, Repeat: TodoRepeatType.Daily),
            ct);
        await harness.Board.ToggleItemAsync(BoardSection.Todo, item.Id, ct);

        // The store still holds yesterday's completion, while the board shows the
        // next occurrence as open. The check must complete today's occurrence.
        day.Today = day.Today.AddDays(1);
        var completed = (TodoItem?)await harness.Board.ToggleItemAsync(BoardSection.Todo, item.Id, ct);

        completed.Should().NotBeNull();
        completed.IsCompleted.Should().BeTrue();
        completed.TodoDueDate.Should().Be(day.Today);
        completed.TodoLastCompletedOn.Should().Be(day.Today);
    }

    [Fact]
    public async Task ToggleTodoAsync_KeepsTheMonthlyAnchorDayAcrossFebruary()
    {
        var day = new TestUserDayService { Today = new DateOnly(2027, 1, 31) };
        var harness = new Harness(userDay: day);
        var ct = CancellationToken.None;
        var item = await harness.Board.CreateItemAsync(BoardSection.Todo, "Pay rent", cancellationToken: ct);
        await harness.Board.UpdateTodoAsync(
            item.Id,
            new UpdateTodoArgs("Pay rent", null, null, null, day.Today,
                Repeat: TodoRepeatType.Monthly, RepeatInterval: 1, RepeatAnchorDay: 31),
            ct);
        await harness.Board.ToggleItemAsync(BoardSection.Todo, item.Id, ct);

        // February clamps the occurrence to the 28th, but the anchor stays on the 31st.
        day.Today = new DateOnly(2027, 2, 28);
        var february = (await harness.Board.GetSnapshotAsync(ct)).Todos.Should().ContainSingle().Subject;
        february.TodoDueDate.Should().Be(new DateOnly(2027, 2, 28));
        february.TodoRepeatAnchorDay.Should().Be(31);

        var completed = (TodoItem?)await harness.Board.ToggleItemAsync(BoardSection.Todo, item.Id, ct);
        completed.Should().NotBeNull();
        completed.TodoDueDate.Should().Be(new DateOnly(2027, 2, 28));

        day.Today = new DateOnly(2027, 3, 31);
        var march = (await harness.Board.GetSnapshotAsync(ct)).Todos.Should().ContainSingle().Subject;
        march.IsCompleted.Should().BeFalse();
        march.TodoDueDate.Should().Be(new DateOnly(2027, 3, 31));
        march.TodoRepeatAnchorDay.Should().Be(31);
    }

    [Fact]
    public async Task SnapshotAsync_IsScopedPerUserKey()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", cancellationToken: ct);

        harness.Users.SetUserKey("OTHER@LOCAL");
        var snapshot = await harness.Board.GetSnapshotAsync(ct);

        snapshot.Habits.Should().BeEmpty();
    }

    [Fact]
    public async Task UserSwitch_KeepsThePreviousUsersBoardAndQueuedWrite()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var item = await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", cancellationToken: ct);

        harness.Users.SetUserKey("OTHER@LOCAL");
        await harness.Board.CreateItemAsync(BoardSection.Todo, "Other", cancellationToken: ct);

        (await harness.Store.FindItemAsync(Harness.UserKey, item.Id, ct)).Should().NotBeNull();
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().ContainSingle()
            .Which.PayloadJson.Should().Contain(item.Id.ToString());

        harness.Users.SetUserKey(Harness.UserKey);
        (await harness.Board.GetSnapshotAsync(ct)).Habits.Should().ContainSingle(x => x.Id == item.Id);
    }

    [Fact]
    public async Task SnapshotAsync_StaleHabitAnchor_ShowsZeroWithoutWipingStore()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var item = await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", cancellationToken: ct);
        await harness.Board.IncrementHabitPlusAsync(item.Id, ct);

        var row = await harness.Store.FindItemAsync(Harness.UserKey, item.Id, ct);
        Assert.NotNull(row);
        row.Counter = 5;
        row.HabitPeriodStart = HabitResetSchedule.PeriodStartFor(
            DateOnly.FromDateTime(DateTime.UtcNow), HabitResetPeriod.Daily).AddDays(-1);
        await harness.Store.UpsertItemAsync(row, ct);

        var snapshot = await harness.Board.GetSnapshotAsync(ct);
        snapshot.Habits.Should().ContainSingle(x => x.Id == item.Id && x.Counter == 0);
    }

    [Fact]
    public async Task IncrementHabitPlusAsync_StaleAnchor_ResetsThenCountsOne()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var item = await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", cancellationToken: ct);

        var row = await harness.Store.FindItemAsync(Harness.UserKey, item.Id, ct);
        Assert.NotNull(row);
        row.Counter = 5;
        row.NegativeCounter = 3;
        row.HabitPeriodStart = HabitResetSchedule.PeriodStartFor(
            DateOnly.FromDateTime(DateTime.UtcNow), HabitResetPeriod.Daily).AddDays(-1);
        await harness.Store.UpsertItemAsync(row, ct);

        var habit = await harness.Board.IncrementHabitPlusAsync(item.Id, ct);

        Assert.NotNull(habit);
        habit.Counter.Should().Be(1);
        habit.NegativeCounter.Should().Be(0);
    }

    [Fact]
    public async Task GetItemAsync_FetchesRemoteWhenMirrorEmpty()
    {
        var ct = CancellationToken.None;
        var itemId = Guid.NewGuid();
        var daily = new DailyItem { Id = itemId, Title = "Water", DailyStartDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-3) };
        var harness = new Harness(new SnapshotHandler(new BoardSnapshot([], [daily], [])));

        var found = await harness.Board.GetItemAsync(itemId, ct);

        Assert.NotNull(found);
        found.Title.Should().Be("Water");
    }

    [Fact]
    public async Task GetItemAsync_ReturnsNullForUnknownIdWithoutNetwork()
    {
        var handler = new CountingHandler();
        var harness = new Harness(handler);
        harness.Status.SetPaused(true);
        var ct = CancellationToken.None;

        var found = await harness.Board.GetItemAsync(Guid.NewGuid(), ct);

        found.Should().BeNull();
        handler.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task SnapshotAsync_DailyCompletedYesterday_ShowsOpenToday()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var id = Guid.NewGuid();
        await harness.Store.UpsertItemAsync(new BoardLocalRow
        {
            Id = id,
            UserKey = Harness.UserKey,
            Section = BoardSection.Daily,
            Title = "Water",
            IsCompleted = true,
            DailyStartDate = today.AddDays(-10),
            DailyLastCompletedOn = today.AddDays(-1)
        }, ct);

        var snapshot = await harness.Board.GetSnapshotAsync(ct);
        var item = await harness.Board.GetItemAsync(id, ct);

        snapshot.Dailies.Should().ContainSingle(x => x.Id == id && !x.IsCompleted);
        var dailyItem = Assert.IsType<DailyItem>(item);
        dailyItem.IsCompleted.Should().BeFalse();
    }

    [Fact]
    public async Task SnapshotAsync_DailySubtaskCheckedYesterday_ShowsOpenToday()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var rowId = Guid.NewGuid();
        var checklist = DailyChecklistJson.Serialize(
        [
            new DailyChecklistItem(rowId, "Warm up", IsDone: true, DoneOn: today.AddDays(-1)),
        ]);
        await harness.Store.UpsertItemAsync(new BoardLocalRow
        {
            Id = Guid.NewGuid(),
            UserKey = Harness.UserKey,
            Section = BoardSection.Daily,
            Title = "Run",
            ChecklistJson = checklist,
            DailyStartDate = today.AddDays(-10)
        }, ct);

        var snapshot = await harness.Board.GetSnapshotAsync(ct);

        var item = snapshot.Dailies.Should().ContainSingle().Subject;
        DailyChecklistJson.Parse(item.ChecklistJson).Should().ContainSingle().Which.IsDone.Should().BeFalse();
    }

    [Fact]
    public async Task CompleteDailyForDateAsync_Yesterday_LeavesTodayOpen()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var yesterday = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);
        var daily = await harness.Board.CreateItemAsync(BoardSection.Daily, "Water", cancellationToken: ct);

        var updatedDaily = await harness.Board.CompleteDailyForDateAsync(daily.Id, yesterday, ct);
        var snapshot = await harness.Board.GetSnapshotAsync(ct);

        Assert.NotNull(updatedDaily);
        updatedDaily.DailyLastCompletedOn.Should().Be(yesterday);
        updatedDaily.IsCompleted.Should().BeFalse();
        snapshot.Dailies.Should().ContainSingle(x => x.Id == daily.Id
            && x.DailyLastCompletedOn == yesterday
            && !x.IsCompleted);
    }

    [Fact]
    public async Task SkipDailyForDateAsync_AllowsToday()
    {
        var userDay = new TestUserDayService { Today = new DateOnly(2026, 8, 12) };
        var harness = new Harness(userDay: userDay);
        var ct = CancellationToken.None;
        var daily = await harness.Board.CreateItemAsync(BoardSection.Daily, "Water", cancellationToken: ct);

        var updatedDaily = await harness.Board.SkipDailyForDateAsync(daily.Id, userDay.Today, ct);

        Assert.NotNull(updatedDaily);
        updatedDaily.IsCompleted.Should().BeFalse();
        updatedDaily.DailySkippedOn.Should().Be(userDay.Today);
        DailySchedule.IsDueOnDate(updatedDaily, userDay.Today).Should().BeFalse();
        var snapshot = await harness.Board.GetSnapshotAsync(ct);
        snapshot.Dailies.Should().ContainSingle(x => x.Id == daily.Id && !x.IsCompleted);
        (await harness.Store.ListOutboxAsync(Harness.UserKey))
            .Should().Contain(x => x.Kind == BoardOutboxOperationKind.SkipDailyForDate);
    }

    [Fact]
    public async Task CompleteDailyAsync_CompletesTodayAndQueuesOneToggle()
    {
        var userDay = new TestUserDayService { Today = new DateOnly(2026, 8, 12) };
        var harness = new Harness(userDay: userDay);
        var ct = CancellationToken.None;
        var daily = await harness.Board.CreateItemAsync(BoardSection.Daily, "Water", cancellationToken: ct);

        var updated = await harness.Board.CompleteDailyAsync(daily.Id, ct);

        Assert.NotNull(updated);
        updated.DailyLastCompletedOn.Should().Be(userDay.Today);
        var snapshot = await harness.Board.GetSnapshotAsync(ct);
        snapshot.Dailies.Should().ContainSingle(x => x.Id == daily.Id && x.DailyLastCompletedOn == userDay.Today);
        (await harness.Store.ListOutboxAsync(Harness.UserKey))
            .Should().Contain(x => x.Kind == BoardOutboxOperationKind.Toggle);
    }

    [Fact]
    public async Task CompleteDailyAsync_ClearsASkipRecordedToday()
    {
        var userDay = new TestUserDayService { Today = new DateOnly(2026, 8, 12) };
        var harness = new Harness(userDay: userDay);
        var ct = CancellationToken.None;
        var daily = await harness.Board.CreateItemAsync(BoardSection.Daily, "Water", cancellationToken: ct);
        await harness.Board.SkipDailyForDateAsync(daily.Id, userDay.Today, ct);

        var updated = await harness.Board.CompleteDailyAsync(daily.Id, ct);

        Assert.NotNull(updated);
        updated.DailySkippedOn.Should().BeNull();
        updated.DailyLastCompletedOn.Should().Be(userDay.Today);
    }

    [Fact]
    public async Task CompleteDailyAsync_LeavesAnAlreadyDoneDailyAlone()
    {
        var userDay = new TestUserDayService { Today = new DateOnly(2026, 8, 12) };
        var harness = new Harness(userDay: userDay);
        var ct = CancellationToken.None;
        var daily = await harness.Board.CreateItemAsync(BoardSection.Daily, "Water", cancellationToken: ct);
        await harness.Board.CompleteDailyAsync(daily.Id, ct);
        var outboxAfterFirst = (await harness.Store.ListOutboxAsync(Harness.UserKey)).Count;

        var second = await harness.Board.CompleteDailyAsync(daily.Id, ct);

        second.Should().BeNull();
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().HaveCount(outboxAfterFirst);
        var snapshot = await harness.Board.GetSnapshotAsync(ct);
        snapshot.Dailies.Should().ContainSingle(x => x.Id == daily.Id && x.DailyLastCompletedOn == userDay.Today);
    }

    [Fact]
    public async Task SkipDailyForDateAsync_RejectsFutureDays()
    {
        var userDay = new TestUserDayService { Today = new DateOnly(2026, 8, 12) };
        var harness = new Harness(userDay: userDay);
        var ct = CancellationToken.None;
        var daily = await harness.Board.CreateItemAsync(BoardSection.Daily, "Water", cancellationToken: ct);

        var updated = await harness.Board.SkipDailyForDateAsync(daily.Id, userDay.Today.AddDays(1), ct);

        updated.Should().BeNull();
    }

    [Fact]
    public async Task UpdateHabitAsync_PersistsTargetCount()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var created = await harness.Board.CreateItemAsync(BoardSection.Habit, "Water", cancellationToken: ct);
        var habit = Assert.IsType<HabitItem>(created);

        var updated = await harness.Board.UpdateHabitAsync(
            habit.Id,
            UpdateHabitArgs.From(habit) with { TargetCount = 8 },
            ct);

        var updatedHabit = Assert.IsType<HabitItem>(updated);
        updatedHabit.TargetCount.Should().Be(8);
        var snapshot = await harness.Board.GetSnapshotAsync(ct);
        snapshot.Habits.Should().ContainSingle(x => x.Id == habit.Id && x.TargetCount == 8);
        var outbox = await harness.Store.ListOutboxAsync(Harness.UserKey);
        var payload = System.Text.Json.JsonSerializer.Deserialize<UpdateHabitOutboxPayload>(
            outbox.Should().ContainSingle(x => x.Kind == BoardOutboxOperationKind.UpdateHabit).Subject.PayloadJson,
            JsonDefaults.Api);
        payload!.TargetCount.Should().Be(8);
    }

    [Fact]
    public async Task UpdateHabitAsync_PersistsPriority()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var created = await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", cancellationToken: ct);
        var habit = Assert.IsType<HabitItem>(created);

        var updated = await harness.Board.UpdateHabitAsync(
            habit.Id,
            UpdateHabitArgs.From(habit) with { Priority = BoardPriority.High },
            ct);

        var updatedHabit = Assert.IsType<HabitItem>(updated);
        updatedHabit.Priority.Should().Be(BoardPriority.High);
        var snapshot = await harness.Board.GetSnapshotAsync(ct);
        snapshot.Habits.Should().ContainSingle(x => x.Id == habit.Id && x.Priority == BoardPriority.High);
        var outbox = await harness.Store.ListOutboxAsync(Harness.UserKey);
        var payload = System.Text.Json.JsonSerializer.Deserialize<UpdateHabitOutboxPayload>(
            outbox.Should().ContainSingle(x => x.Kind == BoardOutboxOperationKind.UpdateHabit).Subject.PayloadJson,
            JsonDefaults.Api);
        payload!.Priority.Should().Be(BoardPriority.High);
    }

    [Fact]
    public async Task UpdateTodoAsync_PersistsPriority()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var created = await harness.Board.CreateItemAsync(BoardSection.Todo, "File taxes", cancellationToken: ct);
        var todo = Assert.IsType<TodoItem>(created);

        var updated = await harness.Board.UpdateTodoAsync(
            todo.Id,
            UpdateTodoArgs.From(todo) with { Priority = BoardPriority.Urgent },
            ct);

        var updatedTodo = Assert.IsType<TodoItem>(updated);
        updatedTodo.Priority.Should().Be(BoardPriority.Urgent);
        var outbox = await harness.Store.ListOutboxAsync(Harness.UserKey);
        var payload = System.Text.Json.JsonSerializer.Deserialize<UpdateTodoOutboxPayload>(
            outbox.Should().ContainSingle(x => x.Kind == BoardOutboxOperationKind.UpdateTodo).Subject.PayloadJson,
            JsonDefaults.Api);
        payload!.Priority.Should().Be(BoardPriority.Urgent);
    }

    [Fact]
    public async Task UpdateHabitAsync_PersistsWeekdaySchedule()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var created = await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", cancellationToken: ct);
        var habit = Assert.IsType<HabitItem>(created);
        var mask = DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday);

        var updated = await harness.Board.UpdateHabitAsync(
            habit.Id,
            UpdateHabitArgs.From(habit) with { Weekdays = mask },
            ct);

        var updatedHabit = Assert.IsType<HabitItem>(updated);
        updatedHabit.HabitWeekdays.Should().Be(mask);
        var snapshot = await harness.Board.GetSnapshotAsync(ct);
        snapshot.Habits.Should().ContainSingle(x => x.Id == habit.Id && x.HabitWeekdays == mask);
        var outbox = await harness.Store.ListOutboxAsync(Harness.UserKey);
        var payload = System.Text.Json.JsonSerializer.Deserialize<UpdateHabitOutboxPayload>(
            outbox.Should().ContainSingle(x => x.Kind == BoardOutboxOperationKind.UpdateHabit).Subject.PayloadJson,
            JsonDefaults.Api);
        payload!.Weekdays.Should().Be(mask);
    }

    [Fact]
    public async Task PostponeDailyAsync_MovesTodaysOccurrenceToTomorrow()
    {
        var userDay = new TestUserDayService { Today = new DateOnly(2026, 8, 12) };
        var harness = new Harness(userDay: userDay);
        var ct = CancellationToken.None;
        var tomorrow = userDay.Today.AddDays(1);
        var daily = await harness.Board.CreateItemAsync(BoardSection.Daily, "Water", cancellationToken: ct);

        var updatedDaily = await harness.Board.PostponeDailyAsync(daily.Id, tomorrow, ct);

        Assert.NotNull(updatedDaily);
        updatedDaily.DailyPostponedUntil.Should().Be(tomorrow);
        var snapshot = await harness.Board.GetSnapshotAsync(ct);
        var item = snapshot.Dailies.Should().ContainSingle(x => x.Id == daily.Id).Subject;
        item.DailyPostponedUntil.Should().Be(tomorrow);
        DailySchedule.IsDueOnDate(item, userDay.Today).Should().BeFalse();
        DailySchedule.IsDueOnDate(item, tomorrow).Should().BeTrue();
        (await harness.Store.ListOutboxAsync(Harness.UserKey))
            .Should().Contain(x => x.Kind == BoardOutboxOperationKind.PostponeDaily);
    }

    [Fact]
    public async Task PostponeDailyAsync_Twice_KeepsFirstMovedFromDay()
    {
        var userDay = new TestUserDayService { Today = new DateOnly(2026, 8, 10) };
        var harness = new Harness(userDay: userDay);
        var ct = CancellationToken.None;
        var monday = userDay.Today;
        var daily = await harness.Board.CreateItemAsync(BoardSection.Daily, "Water", cancellationToken: ct);
        await harness.Board.PostponeDailyAsync(daily.Id, monday.AddDays(1), ct);

        userDay.Today = monday.AddDays(1);
        var updatedDaily = await harness.Board.PostponeDailyAsync(daily.Id, monday.AddDays(2), ct);

        Assert.NotNull(updatedDaily);
        updatedDaily.DailyPostponedFrom.Should().Be(monday);
        updatedDaily.DailyPostponedUntil.Should().Be(monday.AddDays(2));
    }

    [Fact]
    public async Task PostponeDailyAsync_RejectsDatesOtherThanTomorrow()
    {
        var userDay = new TestUserDayService { Today = new DateOnly(2026, 8, 12) };
        var harness = new Harness(userDay: userDay);
        var ct = CancellationToken.None;
        var daily = await harness.Board.CreateItemAsync(BoardSection.Daily, "Water", cancellationToken: ct);

        var updated = await harness.Board.PostponeDailyAsync(daily.Id, userDay.Today.AddDays(2), ct);

        updated.Should().BeNull();
        var row = await harness.Store.FindItemAsync(Harness.UserKey, daily.Id, ct);
        Assert.NotNull(row);
        row.DailyPostponedUntil.Should().BeNull();
    }

    [Fact]
    public async Task TryGetCachedSnapshot_DoesNotReuseYesterdaysSnapshot()
    {
        var userDay = new TestUserDayService { Today = DateOnly.FromDateTime(DateTime.UtcNow) };
        var harness = new Harness(userDay: userDay);
        var ct = CancellationToken.None;
        var today = userDay.Today;
        var id = Guid.NewGuid();
        await harness.Store.UpsertItemAsync(new BoardLocalRow
        {
            Id = id,
            UserKey = Harness.UserKey,
            Section = BoardSection.Daily,
            Title = "Water",
            IsCompleted = true,
            DailyStartDate = today.AddDays(-10),
            DailyLastCompletedOn = today
        }, ct);

        var snapshot = await harness.Board.GetSnapshotAsync(ct);
        harness.Board.TryGetCachedSnapshot(out var cached).Should().BeTrue();

        snapshot.Dailies.Should().ContainSingle(x => x.Id == id && x.IsCompleted);
        Assert.NotNull(cached);
        cached.Dailies.Should().ContainSingle(x => x.Id == id && x.IsCompleted);

        userDay.Today = today.AddDays(1);

        harness.Board.TryGetCachedSnapshot(out _).Should().BeFalse();
    }

    [Fact]
    public async Task GetSnapshotAsync_SecondReadReusesTheCachedSnapshot()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", cancellationToken: ct);

        var first = await harness.Board.GetSnapshotAsync(ct);
        var second = await harness.Board.GetSnapshotAsync(ct);

        ReferenceEquals(first, second).Should().BeTrue();
    }

    [Fact]
    public async Task GetSnapshotAsync_AfterAUserSwitch_DoesNotServeThePreviousUsersSnapshot()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", cancellationToken: ct);
        (await harness.Board.GetSnapshotAsync(ct)).Habits.Should().ContainSingle();

        harness.Users.SetUserKey("OTHER@LOCAL");
        var switched = await harness.Board.GetSnapshotAsync(ct);

        switched.Habits.Should().BeEmpty();
        switched.Dailies.Should().BeEmpty();
        switched.Todos.Should().BeEmpty();
    }

    [Fact]
    public async Task GetSnapshotAsync_AfterAnIncrement_ShowsTheNewCounter()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var item = await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", cancellationToken: ct);
        await harness.Board.GetSnapshotAsync(ct);

        await harness.Board.IncrementHabitPlusAsync(item.Id, ct);
        var snapshot = await harness.Board.GetSnapshotAsync(ct);

        snapshot.Habits.Should().ContainSingle(x => x.Id == item.Id && x.Counter == 1);
    }

    [Fact]
    public async Task GetSnapshotAsync_AfterArchiveAndUnarchive_TracksTheItem()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var item = await harness.Board.CreateItemAsync(BoardSection.Todo, "File taxes", cancellationToken: ct);
        (await harness.Board.GetSnapshotAsync(ct)).Todos.Should().ContainSingle();

        await harness.Board.ArchiveItemAsync(BoardSection.Todo, item.Id, ct);
        (await harness.Board.GetSnapshotAsync(ct)).Todos.Should().BeEmpty();

        await harness.Board.UnarchiveItemAsync(BoardSection.Todo, item.Id, ct);
        (await harness.Board.GetSnapshotAsync(ct)).Todos.Should().ContainSingle(x => x.Id == item.Id);
    }

    [Fact]
    public async Task GetSnapshotAsync_AfterCompletingADaily_KeepsDoneDailiesLast()
    {
        var userDay = new TestUserDayService { Today = new DateOnly(2026, 8, 12) };
        var harness = new Harness(userDay: userDay);
        var ct = CancellationToken.None;
        await harness.Board.CreateItemAsync(BoardSection.Daily, "First", cancellationToken: ct);
        var second = await harness.Board.CreateItemAsync(BoardSection.Daily, "Second", cancellationToken: ct);
        (await harness.Board.GetSnapshotAsync(ct)).Dailies.Select(x => x.Title).Should().Equal("Second", "First");

        await harness.Board.CompleteDailyAsync(second.Id, ct);

        (await harness.Board.GetSnapshotAsync(ct)).Dailies.Select(x => x.Title).Should().Equal("First", "Second");
    }

    [Fact]
    public async Task GetSnapshotAsync_AfterAMutation_KeepsUnchangedSectionsByIdentity()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        await harness.Board.CreateItemAsync(BoardSection.Todo, "Buy milk", cancellationToken: ct);
        var habit = await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", cancellationToken: ct);
        var before = await harness.Board.GetSnapshotAsync(ct);

        await harness.Board.IncrementHabitPlusAsync(habit.Id, ct);
        var after = await harness.Board.GetSnapshotAsync(ct);

        ReferenceEquals(before.Todos, after.Todos).Should().BeTrue();
        after.Habits.Should().ContainSingle(x => x.Id == habit.Id && x.Counter == 1);
    }

    [Fact]
    public async Task GetStreakMapAsync_WhenOffline_ReturnsLocalAndSkipsTheServer()
    {
        var handler = new CountingHandler();
        var harness = new Harness(handler);
        var daily = new DailyItem { Id = Guid.NewGuid(), Title = "Read" };
        var row = BoardLocalRow.FromModel(Harness.UserKey, daily, false);
        row.Counter = 4;
        await harness.Store.UpsertItemAsync(row, CancellationToken.None);
        harness.Status.UpdateOffline(true);

        var map = await harness.Board.GetStreakMapAsync(CancellationToken.None);

        map[daily.Id].Should().Be(4);
        handler.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task GetStreakMapAsync_ReturnsLocalThenAppliesTheRemoteCorrection()
    {
        var daily = new DailyItem { Id = Guid.NewGuid(), Title = "Read" };
        var handler = new BlockingStreakHandler(daily.Id, streak: 9);
        var refresh = new RemoteBoardRefreshService();
        var notified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        refresh.RegisterForRemoteRefresh(() =>
        {
            notified.TrySetResult();
            return Task.CompletedTask;
        });

        var harness = new Harness(handler, refresh: refresh);
        var row = BoardLocalRow.FromModel(Harness.UserKey, daily, false);
        row.Counter = 1;
        await harness.Store.UpsertItemAsync(row, CancellationToken.None);

        var local = await harness.Board.GetStreakMapAsync(CancellationToken.None);

        local[daily.Id].Should().Be(1);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        handler.Release.SetResult();

        await notified.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var corrected = await harness.Store.FindItemAsync(Harness.UserKey, daily.Id, CancellationToken.None);
        corrected!.Counter.Should().Be(9);
    }

    [Fact]
    public async Task UpdateHabitAsync_SortOrderCollision_RebalancesTheSection()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var first = await harness.Board.CreateItemAsync(BoardSection.Habit, "First", cancellationToken: ct);
        var second = await harness.Board.CreateItemAsync(BoardSection.Habit, "Second", cancellationToken: ct);
        var secondRow = await harness.Store.FindItemAsync(Harness.UserKey, second.Id, ct);

        var args = UpdateHabitArgs.From((HabitItem)first) with { SortOrder = secondRow!.SortOrder };
        await harness.Board.UpdateHabitAsync(first.Id, args, ct);

        var rows = await harness.Store.ListItemsAsync(Harness.UserKey, includeArchived: false, ct);
        rows.Select(x => x.SortOrder).Should().BeEquivalentTo([1.0, 2.0]);
        (await harness.Store.ListOutboxAsync(Harness.UserKey))
            .Count(x => x.Kind == BoardOutboxOperationKind.UpdateHabit)
            .Should().Be(1);
    }

    [Fact]
    public async Task RenameItemAsync_CoalescesPendingRenames()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var item = await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", cancellationToken: ct);

        await harness.Board.RenameItemAsync(BoardSection.Habit, item.Id, "Read more", ct);
        await harness.Board.RenameItemAsync(BoardSection.Habit, item.Id, "Read daily", ct);

        var rename = (await harness.Store.ListOutboxAsync(Harness.UserKey))
            .Where(x => x.Kind == BoardOutboxOperationKind.Rename)
            .Should().ContainSingle().Subject;
        SharedJson.Deserialize<RenameOutboxPayload>(rename.PayloadJson)!.Title.Should().Be("Read daily");
        SharedJson.Deserialize<BoardLocalRow>(rename.BaseItemJson!)!.Title.Should().Be("Read");
    }

    [Fact]
    public async Task UpdateTodoAsync_CoalescesPendingUpdates()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var created = await harness.Board.CreateItemAsync(BoardSection.Todo, "File taxes", cancellationToken: ct);
        var todo = Assert.IsType<TodoItem>(created);

        var first = UpdateTodoArgs.From(todo) with { Priority = BoardPriority.High };
        await harness.Board.UpdateTodoAsync(todo.Id, first, ct);
        await harness.Board.UpdateTodoAsync(todo.Id, first with { Priority = BoardPriority.Urgent }, ct);

        var update = (await harness.Store.ListOutboxAsync(Harness.UserKey))
            .Where(x => x.Kind == BoardOutboxOperationKind.UpdateTodo)
            .Should().ContainSingle().Subject;
        SharedJson.Deserialize<UpdateTodoOutboxPayload>(update.PayloadJson)!.Priority.Should().Be(BoardPriority.Urgent);
        SharedJson.Deserialize<BoardLocalRow>(update.BaseItemJson!)!.Priority.Should().Be(BoardPriority.None);
    }

    [Fact]
    public async Task RenameItemAsync_KeepsAnAttemptedRename()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var item = await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", cancellationToken: ct);
        await harness.Board.RenameItemAsync(BoardSection.Habit, item.Id, "Read more", ct);

        var rename = (await harness.Store.ListOutboxAsync(Harness.UserKey))
            .Single(x => x.Kind == BoardOutboxOperationKind.Rename);
        rename.AttemptCount = 1;
        rename.LastAttemptUtc = DateTime.UtcNow;
        await harness.Store.UpdateOutboxAsync(rename, ct);

        await harness.Board.RenameItemAsync(BoardSection.Habit, item.Id, "Read daily", ct);

        (await harness.Store.ListOutboxAsync(Harness.UserKey))
            .Count(x => x.Kind == BoardOutboxOperationKind.Rename)
            .Should().Be(2);
    }

    [Fact]
    public async Task BulkMutations_UpdateArchiveMoveTagAndDueDate_ModifyLocalSnapshotAndQueueOutbox()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var todo1 = Assert.IsType<TodoItem>(await harness.Board.CreateItemAsync(BoardSection.Todo, "Task 1", cancellationToken: ct));
        var todo2 = Assert.IsType<TodoItem>(await harness.Board.CreateItemAsync(BoardSection.Todo, "Task 2", cancellationToken: ct));
        var due = new DateOnly(2026, 12, 20);

        await harness.Board.BulkUpdateTagsAsync(
            [
                new BulkItemTagUpdate(BoardSection.Todo, todo1.Id, "work,urgent"),
                new BulkItemTagUpdate(BoardSection.Todo, todo2.Id, "work,urgent")
            ],
            ct);
        await harness.Board.BulkUpdateTodoDueDatesAsync([todo1, todo2], due, ct);

        var tagged = (await harness.Board.GetSnapshotAsync(ct)).Todos;
        tagged.Should().HaveCount(2);
        tagged.Should().AllSatisfy(x =>
        {
            x.Tags.Should().Contain("work");
            x.TodoDueDate.Should().Be(due);
        });

        await harness.Board.MoveItemsAsync([new BulkItemRef(BoardSection.Todo, todo1.Id), new BulkItemRef(BoardSection.Todo, todo2.Id)], BoardSection.Daily, ct);
        var moved = await harness.Board.GetSnapshotAsync(ct);
        moved.Todos.Should().BeEmpty();
        moved.Dailies.Should().HaveCount(2);

        await harness.Board.ArchiveItemsAsync([new BulkItemRef(BoardSection.Daily, todo1.Id), new BulkItemRef(BoardSection.Daily, todo2.Id)], ct);
        var afterArchive = await harness.Board.GetSnapshotAsync(ct);
        afterArchive.Dailies.Should().BeEmpty();
        (await harness.Board.GetArchivedSnapshotAsync(ct)).Dailies.Should().HaveCount(2);
    }

    [Fact]
    public async Task DeleteItemsAsync_RemovesLocalRowsAndDrainsViaBulkEndpoint()
    {
        var recording = new RecordingBulkDeleteHandler();
        var harness = new Harness(recording);
        var ct = CancellationToken.None;
        var todo1 = await harness.Board.CreateItemAsync(BoardSection.Todo, "A", cancellationToken: ct);
        var todo2 = await harness.Board.CreateItemAsync(BoardSection.Todo, "B", cancellationToken: ct);

        // Mark creates as synced by clearing the outbox so DeleteItemsAsync queues real Delete ops.
        var existingOps = (await harness.Store.ListOutboxAsync(Harness.UserKey, ct)).Select(x => x.OperationId).ToList();
        await ((IBoardLocalStore)harness.Store).DeleteOutboxBatchAsync(existingOps, ct);

        await harness.Board.DeleteItemsAsync([new BulkItemRef(BoardSection.Todo, todo1.Id), new BulkItemRef(BoardSection.Todo, todo2.Id)], ct);

        (await harness.Board.GetSnapshotAsync(ct)).Todos.Should().BeEmpty();
        var pending = await harness.Store.ListOutboxAsync(Harness.UserKey, ct);
        pending.Should().HaveCount(2).And.AllSatisfy(x => x.Kind.Should().Be(BoardOutboxOperationKind.Delete));

        var drainedCount = await harness.Board.TryDrainIndependentBatchAsync(maxBatchSize: 8, ct);

        drainedCount.Should().Be(2);
        recording.BulkDeleteCalls.Should().Be(1);
        recording.SingleDeleteCalls.Should().Be(0);
        (await harness.Store.ListOutboxAsync(Harness.UserKey, ct)).Should().BeEmpty();
    }

    private sealed class RecordingBulkDeleteHandler : HttpMessageHandler
    {
        public int BulkDeleteCalls { get; private set; }
        public int SingleDeleteCalls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (path.EndsWith("/api/board/bulk-delete", StringComparison.Ordinal))
            {
                BulkDeleteCalls++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new BulkDeleteResponse(2), options: JsonDefaults.Api)
                });
            }

            if (path.Contains("/delete", StringComparison.Ordinal))
            {
                SingleDeleteCalls++;
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    private sealed class Harness
    {
        public const string UserKey = "WEBTEST@LOCAL";

        public Harness(
            HttpMessageHandler? handler = null,
            IUserDayService? userDay = null,
            RemoteBoardRefreshService? refresh = null)
        {
            Users = new FakeUserKeys();
            Store = new InMemoryBoardLocalStore();
            Status = new BoardSyncStatus();
            var remote = new RemoteBoardDataService(new FixedHttpFactory(handler ?? new FailingHandler()));
            var services = new FakeServices(refresh);
            Board = new LocalFirstBoardDataService(
                Store,
                Users,
                remote,
                services,
                userDay ?? new TestUserDayService(),
                Status,
                NullLogger<LocalFirstBoardDataService>.Instance);
        }

        public FakeUserKeys Users { get; }

        public InMemoryBoardLocalStore Store { get; }

        public BoardSyncStatus Status { get; }

        public LocalFirstBoardDataService Board { get; }
    }

    private sealed class FakeUserKeys : ICurrentUserKeyProvider
    {
        private string? _key = Harness.UserKey;

        public void SetUserKey(string? key) => _key = key;

        public Task<string?> GetUserKeyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_key);

        public Task<bool> HasAuthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_key is not null);
    }

    private sealed class FakeServices(RemoteBoardRefreshService? refresh = null) : IServiceProvider
    {
        private readonly FakePreferences _prefs = new();

        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(IUserPreferencesService))
            {
                return _prefs;
            }

            return serviceType == typeof(RemoteBoardRefreshService) ? refresh : null;
        }
    }

    private sealed class FakePreferences : IUserPreferencesService
    {
        public event EventHandler? Changed;

        public Task<UserPreferences> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new UserPreferences());

        public Task SaveAsync(UserPreferences preferences, CancellationToken cancellationToken = default)
        {
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }

    private sealed class FixedHttpFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler) { BaseAddress = new Uri("http://localhost/") };
    }

    private sealed class SnapshotHandler(BoardSnapshot snapshot) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath.EndsWith("/api/board", StringComparison.Ordinal) == true)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(snapshot, options: JsonDefaults.Api)
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
    }

    private sealed class CountingHandler : HttpMessageHandler
    {
        private int _callCount;

        public int CallCount => Volatile.Read(ref _callCount);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _callCount);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        }
    }

    private sealed class BlockingStreakHandler(Guid dailyId, int streak) : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new Dictionary<Guid, int> { [dailyId] = streak }, options: JsonDefaults.Api)
            };
        }
    }
}
