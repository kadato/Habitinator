using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Auth;

using Microsoft.AspNetCore.Components.Authorization;

namespace App.Web.Services;

public sealed class WebBoardDataService(
    AuthenticationStateProvider authenticationStateProvider,
    BoardPersistenceService boardPersistenceService) : IBoardDataService, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<BoardSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var userId = await GetCurrentUserIdAsync(cancellationToken);
        return await boardPersistenceService.GetSnapshotAsync(userId, cancellationToken);
    }

    public async Task<BoardItem?> GetItemAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        var userId = await GetCurrentUserIdAsync(cancellationToken);
        return await boardPersistenceService.GetItemAsync(userId, itemId, cancellationToken);
    }

    public Task<BoardItem> CreateItemAsync(BoardSection section, string title, Guid? itemId = null,
        CancellationToken cancellationToken = default) =>
        RunGatedAsync((userId, ct) => boardPersistenceService.CreateItemAsync(userId, section, title, itemId, ct),
            cancellationToken);

    public Task<BoardItem?> RenameItemAsync(BoardSection section, Guid itemId, string title,
        CancellationToken cancellationToken = default) =>
        MutateAsync((userId, ct) => boardPersistenceService.RenameItemAsync(userId, section, itemId, title, null, ct),
            cancellationToken);

    public Task<bool> DeleteItemAsync(BoardSection section, Guid itemId,
        CancellationToken cancellationToken = default) =>
        MutateStatusAsync((userId, ct) => boardPersistenceService.DeleteItemAsync(userId, section, itemId, null, ct),
            cancellationToken);

    public Task<BoardItem?> ArchiveItemAsync(BoardSection section, Guid itemId,
        CancellationToken cancellationToken = default) =>
        MutateAsync((userId, ct) => boardPersistenceService.ArchiveItemAsync(userId, section, itemId, null, ct),
            cancellationToken);

    public Task<BoardItem?> UnarchiveItemAsync(BoardSection section, Guid itemId,
        CancellationToken cancellationToken = default) =>
        MutateAsync((userId, ct) => boardPersistenceService.UnarchiveItemAsync(userId, section, itemId, null, ct),
            cancellationToken);

    public Task<BoardItem?> MoveItemAsync(BoardSection section, BoardSection targetSection, Guid itemId,
        CancellationToken cancellationToken = default) =>
        MutateAsync((userId, ct) => boardPersistenceService.MoveItemAsync(userId, section, itemId, targetSection, null, ct),
            cancellationToken);

    public async Task<BoardSnapshot> GetArchivedSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var userId = await GetCurrentUserIdAsync(cancellationToken);
        return await boardPersistenceService.GetArchivedSnapshotAsync(userId, cancellationToken);
    }

    public Task<BoardItem?> ToggleItemAsync(BoardSection section, Guid itemId,
        CancellationToken cancellationToken = default) =>
        MutateAsync((userId, ct) => boardPersistenceService.ToggleItemAsync(userId, section, itemId, null, ct),
            cancellationToken);

    public Task<DailyItem?> CompleteDailyAsync(Guid itemId, CancellationToken cancellationToken = default) =>
        MutateTypedAsync<DailyItem>(
            (userId, ct) => boardPersistenceService.ToggleItemAsync(userId, BoardSection.Daily, itemId, null, ct),
            cancellationToken);

    public Task<DailyItem?> CompleteDailyForDateAsync(Guid itemId, DateOnly completedOn,
        CancellationToken cancellationToken = default) =>
        MutateTypedAsync<DailyItem>((userId, ct) => boardPersistenceService.CompleteDailyForDateAsync(userId, itemId, completedOn, null, ct),
            cancellationToken);

    public Task<DailyItem?> SkipDailyForDateAsync(Guid itemId, DateOnly skippedOn,
        CancellationToken cancellationToken = default) =>
        MutateTypedAsync<DailyItem>((userId, ct) => boardPersistenceService.SkipDailyForDateAsync(userId, itemId, skippedOn, null, ct),
            cancellationToken);

    public Task<DailyItem?> PostponeDailyAsync(Guid itemId, DateOnly until,
        CancellationToken cancellationToken = default) =>
        MutateTypedAsync<DailyItem>((userId, ct) => boardPersistenceService.PostponeDailyAsync(userId, itemId, until, null, ct),
            cancellationToken);

    public Task<HabitItem?> IncrementHabitPlusAsync(Guid itemId, CancellationToken cancellationToken = default) =>
        MutateTypedAsync<HabitItem>((userId, ct) => boardPersistenceService.IncrementHabitPlusAsync(userId, itemId, null, ct),
            cancellationToken);

    public Task<HabitItem?> IncrementHabitMinusAsync(Guid itemId, CancellationToken cancellationToken = default) =>
        MutateTypedAsync<HabitItem>((userId, ct) => boardPersistenceService.IncrementHabitMinusAsync(userId, itemId, null, ct),
            cancellationToken);

    public Task<BoardItem?> UpdateHabitAsync(
        Guid itemId,
        UpdateHabitArgs args,
        CancellationToken cancellationToken = default) =>
        MutateAsync((userId, ct) => boardPersistenceService.UpdateHabitAsync(userId, itemId, args, ct),
            cancellationToken);

    public Task<BoardItem?> UpdateTodoAsync(
        Guid itemId,
        UpdateTodoArgs args,
        CancellationToken cancellationToken = default) =>
        MutateAsync((userId, ct) => boardPersistenceService.UpdateTodoAsync(userId, itemId, args, ct),
            cancellationToken);

    public Task<BoardItem?> UpdateDailyAsync(
        Guid itemId,
        UpdateDailyArgs args,
        CancellationToken cancellationToken = default) =>
        MutateAsync((userId, ct) => boardPersistenceService.UpdateDailyAsync(userId, itemId, args, ct),
            cancellationToken);

    public Task<int> DeleteItemsAsync(
        IReadOnlyList<BulkItemRef> items,
        CancellationToken cancellationToken = default) =>
        items.Count == 0
            ? Task.FromResult(0)
            : RunGatedAsync((userId, ct) => boardPersistenceService.BulkDeleteAsync(
                userId, [.. items.Select(i => i.Id)], ct), cancellationToken);

    public Task<IReadOnlyList<BoardItem>> ArchiveItemsAsync(
        IReadOnlyList<BulkItemRef> items,
        CancellationToken cancellationToken = default) =>
        items.Count == 0
            ? Task.FromResult<IReadOnlyList<BoardItem>>([])
            : RunGatedAsync((userId, ct) => boardPersistenceService.BulkArchiveBestEffortAsync(
                userId, [.. items.Select(i => i.Id)], ct), cancellationToken);

    public Task<IReadOnlyList<BoardItem>> MoveItemsAsync(
        IReadOnlyList<BulkItemRef> items,
        BoardSection targetSection,
        CancellationToken cancellationToken = default) =>
        items.Count == 0
            ? Task.FromResult<IReadOnlyList<BoardItem>>([])
            : RunGatedAsync((userId, ct) => boardPersistenceService.BulkMoveAsync(
                userId, [.. items.Select(i => i.Id)], targetSection, ct), cancellationToken);

    public Task<IReadOnlyList<BoardItem>> BulkUpdateTagsAsync(
        IReadOnlyList<BulkItemTagUpdate> updates,
        CancellationToken cancellationToken = default) =>
        updates.Count == 0
            ? Task.FromResult<IReadOnlyList<BoardItem>>([])
            : RunGatedAsync((userId, ct) => boardPersistenceService.BulkUpdateTagsAsync(
                userId, [.. updates.Select(u => new BulkTagEntry(u.ItemId, u.Tags))], ct), cancellationToken);

    public Task<IReadOnlyList<BoardItem>> BulkUpdateTodoDueDatesAsync(
        IReadOnlyList<TodoItem> items,
        DateOnly? dueDate,
        CancellationToken cancellationToken = default) =>
        items.Count == 0
            ? Task.FromResult<IReadOnlyList<BoardItem>>([])
            : RunGatedAsync((userId, ct) => boardPersistenceService.BulkUpdateTodoDueDatesAsync(
                userId, [.. items.Select(i => i.Id)], dueDate, ct), cancellationToken);

    public async Task<Dictionary<Guid, int>> GetStreakMapAsync(CancellationToken cancellationToken = default)
    {
        var userId = await GetCurrentUserIdAsync(cancellationToken);
        return await boardPersistenceService.GetDailyStreakMapAsync(userId, cancellationToken);
    }

    private async Task<Guid> GetCurrentUserIdAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var state = await authenticationStateProvider.GetAuthenticationStateAsync();
        return AuthenticatedUserId.TryGet(state.User)
            ?? throw new InvalidOperationException("Sign in required.");
    }
    private Task<BoardItem?> MutateAsync(Func<Guid, CancellationToken, Task<BoardMutationResult>> op,
        CancellationToken cancellationToken) =>
        MutateCoreAsync(op, r => r.Status == BoardMutationStatus.Ok ? r.Item : null, cancellationToken);

    /// <summary>Runs a typed mutation and returns the item as its section type, or null when the server refused it.</summary>
    private Task<TItem?> MutateTypedAsync<TItem>(
        Func<Guid, CancellationToken, Task<BoardMutationResult>> op,
        CancellationToken cancellationToken)
        where TItem : BoardItem =>
        MutateCoreAsync(op, r => r.Status == BoardMutationStatus.Ok ? r.Item as TItem : null, cancellationToken);

    private Task<bool> MutateStatusAsync(Func<Guid, CancellationToken, Task<BoardMutationResult>> op,
        CancellationToken cancellationToken) =>
        MutateCoreAsync(op, r => r.Status == BoardMutationStatus.Ok, cancellationToken);

    private Task<TResult> MutateCoreAsync<TResult>(
        Func<Guid, CancellationToken, Task<BoardMutationResult>> op,
        Func<BoardMutationResult, TResult> map,
        CancellationToken cancellationToken) =>
        RunGatedAsync(async (userId, ct) => map(await op(userId, ct)), cancellationToken);

    private async Task<TResult> RunGatedAsync<TResult>(
        Func<Guid, CancellationToken, Task<TResult>> op,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var userId = await GetCurrentUserIdAsync(cancellationToken);
            return await op(userId, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _gate.Dispose();
    }
}
