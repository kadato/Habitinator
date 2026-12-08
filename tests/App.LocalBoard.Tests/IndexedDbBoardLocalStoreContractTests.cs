using App.Shared.RCL.Models;
using App.Shared.RCL.Services.Board.Local;
using App.Web.Client.Services;

using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

namespace App.LocalBoard.Tests;

public sealed class IndexedDbBoardLocalStoreContractTests : BoardLocalStoreContract
{
    private readonly FakeJsRuntime _js = new();

    protected override Task<IBoardLocalStore> CreateStoreAsync() => CreateStore();

    [Fact]
    public async Task PersistedState_RehydratesInANewStore()
    {
        var id = Guid.NewGuid();
        await Store.UpsertItemAsync(new BoardLocalRow
        {
            Id = id,
            UserKey = "alice",
            Section = BoardSection.Habit,
            Title = "persisted",
            Counter = 4
        });
        await Store.SetMetaAsync(new BoardStoreMeta { BoundUserKey = "alice" });
        await Store.FlushAsync();

        var reloaded = await CreateStore();
        await reloaded.EnsureReadyAsync();

        var row = await reloaded.FindItemAsync("alice", id);
        row.Should().BeEquivalentTo(new { Title = "persisted", Counter = 4 });
        (await reloaded.GetMetaAsync()).BoundUserKey.Should().Be("alice");
    }

    private Task<IBoardLocalStore> CreateStore() =>
        Task.FromResult<IBoardLocalStore>(new IndexedDbBoardLocalStore(
            _js,
            NullLogger<IndexedDbBoardLocalStore>.Instance));

    [Fact]
    public async Task Flush_PersistsOnlyTheRowsThatChanged()
    {
        var first = Row("alice", "first");
        var second = Row("alice", "second");
        await Store.UpsertItemsAsync([first, second]);
        await Store.FlushAsync();

        _js.LastPayload.Should().NotBeNull();
        _js.LastPayload.ReplaceItems.Should().BeFalse();
        _js.LastPayload.Items.Should().HaveCount(2);

        first.Title = "renamed";
        await Store.UpsertItemAsync(first);
        await Store.FlushAsync();

        _js.LastPayload.ReplaceItems.Should().BeFalse();
        _js.LastPayload.Items.Should().ContainSingle().Which.Id.Should().Be(first.Id);
        _js.LastPayload.DeletedItemIds.Should().BeEmpty();

        await Store.DeleteItemAsync("alice", second.Id);
        await Store.FlushAsync();

        _js.LastPayload.Items.Should().BeEmpty();
        _js.LastPayload.DeletedItemIds.Should().ContainSingle().Which.Should().Be(second.Id);
    }

    [Fact]
    public async Task Flush_PersistsOnlyTheOutboxEntriesThatChanged()
    {
        var first = new BoardOutboxEntry
        {
            OperationId = Guid.NewGuid(),
            UserKey = "alice",
            Kind = BoardOutboxOperationKind.Create,
            PayloadJson = """{"title":"first"}"""
        };
        var second = new BoardOutboxEntry
        {
            OperationId = Guid.NewGuid(),
            UserKey = "alice",
            Kind = BoardOutboxOperationKind.Create,
            PayloadJson = """{"title":"second"}"""
        };
        await Store.EnqueueOutboxAsync(first);
        await Store.EnqueueOutboxAsync(second);
        await Store.FlushAsync();

        first.AttemptCount = 3;
        await Store.UpdateOutboxAsync(first);
        await Store.FlushAsync();

        _js.LastPayload.Should().NotBeNull();
        _js.LastPayload.ReplaceOutbox.Should().BeFalse();
        _js.LastPayload.Outbox.Should().ContainSingle().Which.OperationId.Should().Be(first.OperationId);
    }

    [Fact]
    public async Task FailedPersist_ReportsLocalStoreProblemUntilTheNextSuccessfulSave()
    {
        var status = new BoardSyncStatus();
        await using var store = new IndexedDbBoardLocalStore(
            _js,
            NullLogger<IndexedDbBoardLocalStore>.Instance,
            status);
        await store.EnsureReadyAsync();
        await store.UpsertItemAsync(Row("alice", "retry"));
        _js.FailNextSave = true;

        await store.FlushAsync();

        status.LocalStoreProblem.Should().NotBeNullOrWhiteSpace();

        await store.FlushAsync();

        status.LocalStoreProblem.Should().BeNull();
    }

    [Fact]
    public async Task FailedPersist_RetriesThePendingRowsOnTheNextFlush()
    {
        var row = Row("alice", "retry");
        await Store.UpsertItemAsync(row);
        await Store.FlushAsync();
        var savesBefore = _js.SaveCount;

        row.Title = "after failure";
        await Store.UpsertItemAsync(row);
        _js.FailNextSave = true;
        await Store.FlushAsync();

        _js.SaveCount.Should().Be(savesBefore, "the simulated write must fail");
        await Store.FlushAsync();

        _js.SaveCount.Should().Be(savesBefore + 1);
        var reloaded = await CreateStore();
        await reloaded.EnsureReadyAsync();
        (await reloaded.FindItemAsync("alice", row.Id))!.Title.Should().Be("after failure");
    }

    [Fact]
    public async Task ClearAllState_PersistsOneClearInsteadOfRowDeletes()
    {
        await Store.UpsertItemAsync(Row("alice", "item"));
        await Store.EnqueueOutboxAsync(new BoardOutboxEntry
        {
            OperationId = Guid.NewGuid(),
            UserKey = "alice",
            Kind = BoardOutboxOperationKind.Create,
            PayloadJson = "{}"
        });
        await Store.FlushAsync();

        await Store.ClearAllStateAsync();
        await Store.FlushAsync();

        _js.LastPayload.Should().NotBeNull();
        _js.LastPayload.ClearAll.Should().BeTrue();
        _js.LastPayload.Items.Should().BeEmpty();
        _js.LastPayload.DeletedItemIds.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyItemMutation_PersistsRowAndOutboxInOneSave()
    {
        var row = Row("alice", "durable");
        var entry = new BoardOutboxEntry
        {
            OperationId = Guid.NewGuid(),
            UserKey = "alice",
            Kind = BoardOutboxOperationKind.Create,
            PayloadJson = "{}"
        };
        var savesBefore = _js.SaveCount;

        await Store.ApplyItemMutationAsync(row, deleteItem: false, entry);

        _js.SaveCount.Should().Be(savesBefore + 1);
        _js.LastPayload.Should().NotBeNull();
        _js.LastPayload.Items.Should().ContainSingle().Which.Id.Should().Be(row.Id);
        _js.LastPayload.Outbox.Should().ContainSingle().Which.OperationId.Should().Be(entry.OperationId);

        // The rows must survive a new store even without a Flush call.
        var reloaded = await CreateStore();
        await reloaded.EnsureReadyAsync();
        (await reloaded.FindItemAsync("alice", row.Id)).Should().NotBeNull();
        (await reloaded.FindOutboxAsync(entry.OperationId)).Should().NotBeNull();
    }

    [Fact]
    public async Task ApplyItemMutation_Delete_PersistsDeletionAcrossReload()
    {
        var row = Row("alice", "delete-me");
        await Store.UpsertItemAsync(row);
        await Store.FlushAsync();

        var entry = new BoardOutboxEntry
        {
            OperationId = Guid.NewGuid(),
            UserKey = "alice",
            Kind = BoardOutboxOperationKind.Delete,
            PayloadJson = "{}"
        };

        await Store.ApplyItemMutationAsync(row, deleteItem: true, entry);

        _js.LastPayload.Should().NotBeNull();
        _js.LastPayload.DeletedItemIds.Should().Contain(row.Id);
        _js.LastPayload.Outbox.Should().ContainSingle().Which.OperationId.Should().Be(entry.OperationId);

        var reloaded = await CreateStore();
        await reloaded.EnsureReadyAsync();
        (await reloaded.FindItemAsync("alice", row.Id)).Should().BeNull();
        (await reloaded.FindOutboxAsync(entry.OperationId)).Should().NotBeNull();
    }

    private static BoardLocalRow Row(string userKey, string title) => new()
    {
        Id = Guid.NewGuid(),
        UserKey = userKey,
        Section = BoardSection.Habit,
        Title = title
    };
}
