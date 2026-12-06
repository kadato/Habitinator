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

    private static UserActivityEventRecord Event(string label, TimeSpan offset) =>
        new(DateTimeOffset.UtcNow.Add(offset), ActivityEventType.HabitPlus, null, null, label);
}
