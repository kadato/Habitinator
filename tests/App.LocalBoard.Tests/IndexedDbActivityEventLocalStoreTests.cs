using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Client.Services;

using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

namespace App.LocalBoard.Tests;

public sealed class IndexedDbActivityEventLocalStoreTests
{
    [Fact]
    public async Task Append_ReadsBackPerUser_AndClearRemovesOnlyThatUser()
    {
        var js = new FakeJsRuntime();
        using var store = new IndexedDbActivityEventLocalStore(
            js,
            NullLogger<IndexedDbActivityEventLocalStore>.Instance);

        await store.AppendAsync("A", Event("A first", TimeSpan.Zero));
        await store.AppendAsync("B", Event("B first", TimeSpan.Zero));
        await store.AppendAsync("A", Event("A second", TimeSpan.FromMinutes(1)));

        var a = await store.ReadAllAsync("A");
        a.Select(x => x.CustomLabel).Should().Equal("A first", "A second");
        (await store.ReadAllAsync("B")).Should().ContainSingle();

        await store.ClearAsync("A");

        (await store.ReadAllAsync("A")).Should().BeEmpty();
        (await store.ReadAllAsync("B")).Should().ContainSingle();
    }

    [Fact]
    public async Task AppendMany_AddsEveryRowInOneBatch()
    {
        var js = new FakeJsRuntime();
        using var store = new IndexedDbActivityEventLocalStore(
            js,
            NullLogger<IndexedDbActivityEventLocalStore>.Instance);

        await store.AppendManyAsync(
            "A",
            [
                Event("First", TimeSpan.Zero),
                Event("Second", TimeSpan.FromMinutes(1))
            ]);

        (await store.ReadAllAsync("A")).Select(x => x.CustomLabel)
            .Should().Equal("First", "Second");
    }

    [Fact]
    public async Task ReadRange_ReturnsOnlyTheRequestedWindow()
    {
        var js = new FakeJsRuntime();
        using var store = new IndexedDbActivityEventLocalStore(
            js,
            NullLogger<IndexedDbActivityEventLocalStore>.Instance);
        var now = DateTimeOffset.UtcNow;
        await store.AppendAsync("A", new UserActivityEventRecord(now.AddHours(-2), ActivityEventType.HabitPlus, null, null, "Older"));
        await store.AppendAsync("A", new UserActivityEventRecord(now.AddHours(-1), ActivityEventType.HabitPlus, null, null, "Inside"));
        await store.AppendAsync("A", new UserActivityEventRecord(now.AddHours(1), ActivityEventType.HabitPlus, null, null, "Newer"));

        var range = await store.ReadRangeAsync("A", now.AddMinutes(-90), now.AddMinutes(30));

        range.Should().ContainSingle().Which.CustomLabel.Should().Be("Inside");
    }

    [Fact]
    public async Task PruneBefore_RemovesOldEventsForOnlyTheRequestedUser()
    {
        var js = new FakeJsRuntime();
        using var store = new IndexedDbActivityEventLocalStore(
            js,
            NullLogger<IndexedDbActivityEventLocalStore>.Instance);
        var now = DateTimeOffset.UtcNow;
        await store.AppendAsync("A", new UserActivityEventRecord(now.AddDays(-2), ActivityEventType.HabitPlus, null, null, "Old A"));
        await store.AppendAsync("A", new UserActivityEventRecord(now, ActivityEventType.HabitPlus, null, null, "Fresh A"));
        await store.AppendAsync("B", new UserActivityEventRecord(now.AddDays(-2), ActivityEventType.HabitPlus, null, null, "Old B"));

        await store.PruneBeforeAsync("A", now.AddDays(-1));

        (await store.ReadAllAsync("A")).Select(x => x.CustomLabel).Should().Equal("Fresh A");
        (await store.ReadAllAsync("B")).Select(x => x.CustomLabel).Should().Equal("Old B");
    }

    private static UserActivityEventRecord Event(string label, TimeSpan offset) =>
        new(DateTimeOffset.UtcNow.Add(offset), ActivityEventType.HabitPlus, null, null, label);
}
