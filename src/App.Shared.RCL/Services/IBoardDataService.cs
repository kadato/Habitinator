using App.Shared.RCL.Models;
using App.Shared.RCL.Services.Board.Local;

namespace App.Shared.RCL.Services;

public sealed record UpdateHabitArgs(
    string Title,
    string? Notes,
    string? Tags,
    bool TrackPlus,
    bool TrackMinus,
    HabitResetPeriod ResetPeriod,
    int Counter,
    int NegativeCounter,
    string? ChecklistJson = null,
    double? SortOrder = null,
    DateTimeOffset? ExpectedUpdatedAtUtc = null,
    int? TargetCount = null,
    int Weekdays = 0,
    BoardPriority Priority = BoardPriority.None,
    string? Cue = null,
    string? MinimumVersion = null)
{
    public static UpdateHabitArgs From(HabitItem item) => new(
        item.Title,
        item.Notes,
        item.Tags,
        item.TrackPlus,
        item.TrackMinus,
        item.ResetPeriod,
        item.Counter,
        item.NegativeCounter,
        item.ChecklistJson,
        item.SortOrder,
        TargetCount: item.TargetCount,
        Weekdays: item.HabitWeekdays,
        Priority: item.Priority,
        Cue: item.Cue,
        MinimumVersion: item.MinimumVersion);
}

public sealed record UpdateTodoArgs(
    string Title,
    string? Notes,
    string? Tags,
    string? ChecklistJson,
    DateOnly? DueDate,
    double? SortOrder = null,
    DateTimeOffset? ExpectedUpdatedAtUtc = null,
    TodoRepeatType Repeat = TodoRepeatType.None,
    int RepeatInterval = 1,
    DateOnly? RepeatEndDate = null,
    int? RepeatAnchorDay = null,
    BoardPriority Priority = BoardPriority.None,
    bool IsHardDeadline = false)
{
    public static UpdateTodoArgs From(TodoItem item) => new(
        item.Title,
        item.Notes,
        item.Tags,
        item.ChecklistJson,
        item.TodoDueDate,
        item.SortOrder,
        Repeat: item.TodoRepeat,
        RepeatInterval: item.TodoRepeatInterval,
        RepeatEndDate: item.TodoRepeatEndDate,
        RepeatAnchorDay: item.TodoRepeatAnchorDay,
        Priority: item.Priority,
        IsHardDeadline: item.IsHardDeadline);

    /// <summary>
    ///     Moves the occurrence and re-anchors the series to the new day. Use this for a user's
    ///     move or defer, not for the automatic roll-forward, which keeps the stored anchor.
    /// </summary>
    public UpdateTodoArgs WithDueDate(DateOnly? dueDate) => this with
    {
        DueDate = dueDate,
        RepeatAnchorDay = TodoRepeatSchedule.AnchorDayFor(Repeat, dueDate)
    };
}

public sealed record UpdateDailyArgs(
    string Title,
    string? Notes,
    string? Tags,
    DateOnly? StartDate,
    DailyRepeatType Repeat,
    int RepeatInterval,
    string? ChecklistJson,
    int Counter,
    double? SortOrder = null,
    DateTimeOffset? ExpectedUpdatedAtUtc = null,
    int Weekdays = 0,
    BoardPriority Priority = BoardPriority.None,
    bool RestoreOccurrenceState = false,
    DateOnly? PostponedUntil = null,
    DateOnly? PostponedFrom = null,
    DateOnly? SkippedOn = null,
    string? Cue = null,
    string? MinimumVersion = null)
{
    public static UpdateDailyArgs From(DailyItem item) => new(
        item.Title,
        item.Notes,
        item.Tags,
        item.DailyStartDate,
        item.DailyRepeat,
        item.DailyRepeatInterval,
        item.ChecklistJson,
        item.Counter,
        item.SortOrder,
        null,
        item.DailyWeekdays,
        item.Priority,
        Cue: item.Cue,
        MinimumVersion: item.MinimumVersion);
}

/// <summary>
///     The read side of the board. Components that only render data take this
///     interface, so they cannot accidentally gain a write dependency.
/// </summary>
public interface IBoardReadService
{
    Task<BoardSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);

    bool TryGetCachedSnapshot(out BoardSnapshot? snapshot)
    {
        snapshot = null;
        return false;
    }

    /// <summary>Fetches a single active board item by id, or null when not found.</summary>
    Task<BoardItem?> GetItemAsync(Guid itemId, CancellationToken cancellationToken = default);

    Task<BoardSnapshot> GetArchivedSnapshotAsync(CancellationToken cancellationToken = default);

    Task<Dictionary<Guid, int>> GetStreakMapAsync(CancellationToken cancellationToken = default);

    /// <summary>Queued local board writes the server has not acknowledged. Zero on hosts without a local mirror.</summary>
    Task<int> GetPendingOutboxCountAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);

    /// <summary>Queued local board writes, for per-card pending markers. Empty on hosts without a local mirror.</summary>
    Task<IReadOnlyList<BoardOutboxEntry>> GetPendingOutboxAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<BoardOutboxEntry>>([]);
}

/// <summary>The write side of the board.</summary>
public interface IBoardMutationService
{
    Task<BoardItem> CreateItemAsync(BoardSection section, string title, Guid? itemId = null, CancellationToken cancellationToken = default);

    Task<BoardItem?> RenameItemAsync(BoardSection section, Guid itemId, string title,
        CancellationToken cancellationToken = default);

    Task<bool> DeleteItemAsync(BoardSection section, Guid itemId, CancellationToken cancellationToken = default);

    Task<BoardItem?> ArchiveItemAsync(BoardSection section, Guid itemId, CancellationToken cancellationToken = default);

    Task<BoardItem?> UnarchiveItemAsync(BoardSection section, Guid itemId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Converts an item to another section. Title, notes, tags, checklist, and sort order
    ///     stay; completion, counters, schedules, and dates reset for the target section.
    /// </summary>
    Task<BoardItem?> MoveItemAsync(BoardSection section, BoardSection targetSection, Guid itemId,
        CancellationToken cancellationToken = default);

    Task<BoardItem?> ToggleItemAsync(BoardSection section, Guid itemId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Completes today's daily occurrence. A postponed or skipped occurrence is cleared first,
    ///     because the check lands on today. Returns null when the daily is already complete for
    ///     today, so a second Done does nothing.
    /// </summary>
    Task<DailyItem?> CompleteDailyAsync(Guid itemId, CancellationToken cancellationToken = default);

    /// <summary>Sets the daily's last completion to a specific past calendar day in UTC, for backdating completion.</summary>
    Task<DailyItem?> CompleteDailyForDateAsync(Guid itemId, DateOnly completedOn,
        CancellationToken cancellationToken = default);

    /// <summary>Marks a past scheduled day as skipped. The skipped day bridges the streak and does not count as completed.</summary>
    Task<DailyItem?> SkipDailyForDateAsync(Guid itemId, DateOnly skippedOn,
        CancellationToken cancellationToken = default);

    /// <summary>Moves today's daily occurrence to <paramref name="until" />. The repeat schedule is unchanged.</summary>
    Task<DailyItem?> PostponeDailyAsync(Guid itemId, DateOnly until,
        CancellationToken cancellationToken = default);

    Task<HabitItem?> IncrementHabitPlusAsync(Guid itemId, CancellationToken cancellationToken = default);

    Task<HabitItem?> IncrementHabitMinusAsync(Guid itemId, CancellationToken cancellationToken = default);

    Task<BoardItem?> UpdateHabitAsync(
        Guid itemId,
        UpdateHabitArgs args,
        CancellationToken cancellationToken = default);

    Task<BoardItem?> UpdateTodoAsync(
        Guid itemId,
        UpdateTodoArgs args,
        CancellationToken cancellationToken = default);

    Task<BoardItem?> UpdateDailyAsync(
        Guid itemId,
        UpdateDailyArgs args,
        CancellationToken cancellationToken = default);
}

/// <summary>
///     The full board contract. Most code should take <see cref="IBoardReadService"/>
///     or <see cref="IBoardMutationService"/> instead.
/// </summary>
public interface IBoardDataService : IBoardReadService, IBoardMutationService
{
    async Task<int> DeleteItemsAsync(
        IReadOnlyList<BulkItemRef> items,
        CancellationToken cancellationToken = default)
    {
        var deleted = 0;
        foreach (var item in items)
        {
            if (await DeleteItemAsync(item.Section, item.Id, cancellationToken))
            {
                deleted++;
            }
        }

        return deleted;
    }

    async Task<IReadOnlyList<BoardItem>> ArchiveItemsAsync(
        IReadOnlyList<BulkItemRef> items,
        CancellationToken cancellationToken = default)
    {
        List<BoardItem> archived = [];
        foreach (var item in items)
        {
            if (await ArchiveItemAsync(item.Section, item.Id, cancellationToken) is { } updated)
            {
                archived.Add(updated);
            }
        }

        return archived;
    }

    async Task<IReadOnlyList<BoardItem>> MoveItemsAsync(
        IReadOnlyList<BulkItemRef> items,
        BoardSection targetSection,
        CancellationToken cancellationToken = default)
    {
        List<BoardItem> moved = [];
        foreach (var item in items)
        {
            if (await MoveItemAsync(item.Section, targetSection, item.Id, cancellationToken) is { } updated)
            {
                moved.Add(updated);
            }
        }

        return moved;
    }

    async Task<IReadOnlyList<BoardItem>> BulkUpdateTagsAsync(
        IReadOnlyList<BulkItemTagUpdate> updates,
        CancellationToken cancellationToken = default)
    {
        List<BoardItem> updatedItems = [];
        foreach (var update in updates)
        {
            var current = await GetItemAsync(update.ItemId, cancellationToken);
            BoardItem? updated = current switch
            {
                HabitItem habit => await UpdateHabitAsync(habit.Id, UpdateHabitArgs.From(habit) with { Tags = update.Tags }, cancellationToken),
                DailyItem daily => await UpdateDailyAsync(daily.Id, UpdateDailyArgs.From(daily) with { Tags = update.Tags }, cancellationToken),
                TodoItem todo => await UpdateTodoAsync(todo.Id, UpdateTodoArgs.From(todo) with { Tags = update.Tags }, cancellationToken),
                _ => null
            };
            if (updated is not null)
            {
                updatedItems.Add(updated);
            }
        }

        return updatedItems;
    }

    async Task<IReadOnlyList<BoardItem>> BulkUpdateTodoDueDatesAsync(
        IReadOnlyList<TodoItem> items,
        DateOnly? dueDate,
        CancellationToken cancellationToken = default)
    {
        List<BoardItem> updatedItems = [];
        foreach (var todo in items)
        {
            var updated = await UpdateTodoAsync(
                todo.Id,
                UpdateTodoArgs.From(todo).WithDueDate(dueDate) with
                {
                    ExpectedUpdatedAtUtc = todo.ServerUpdatedAtUtc
                },
                cancellationToken);
            if (updated is not null)
            {
                updatedItems.Add(updated);
            }
        }

        return updatedItems;
    }
}
