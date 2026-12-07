using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;

using FluentAssertions;

namespace App.Shared.Tests;

public sealed class LocalActivityEventStoreTests
{
    [Fact]
    public async Task AppendAsync_AddsEveryEventToTheLocalStore()
    {
        var local = new InMemoryActivityEventLocalStore();
        using var events = new LocalActivityEventStore(local);

        for (var i = 0; i < 5; i++)
        {
            await events.AppendAsync(new UserActivityEventRecord(
                DateTimeOffset.UtcNow.AddSeconds(i), ActivityEventType.HabitPlus, null, null, $"Event {i}"));
        }

        var all = await events.GetAllAsync();
        all.Should().HaveCount(5);
        all.Select(x => x.CustomLabel).Should().Contain("Event 4");
    }

    [Fact]
    public async Task AppendAsync_PrunesEventsOlderThanTheRetentionWindow()
    {
        var local = new InMemoryActivityEventLocalStore();
        using var events = new LocalActivityEventStore(local);
        var now = DateTimeOffset.UtcNow;
        await local.AppendAsync(
            ActivityLocalKeys.Events(null),
            new UserActivityEventRecord(now.AddDays(-401), ActivityEventType.HabitPlus, null, null, "Old"));

        await events.AppendAsync(new UserActivityEventRecord(
            now, ActivityEventType.HabitPlus, null, null, "Fresh"));

        var all = await events.GetAllAsync();
        all.Should().ContainSingle().Which.CustomLabel.Should().Be("Fresh");
    }

    [Fact]
    public async Task GetInRangeAsync_ReadsOnlyTheRequestedWindow()
    {
        var local = new InMemoryActivityEventLocalStore();
        using var events = new LocalActivityEventStore(local);
        var now = DateTimeOffset.UtcNow;
        await events.AppendAsync(new UserActivityEventRecord(now.AddHours(-2), ActivityEventType.HabitPlus, null, null, "Older"));
        await events.AppendAsync(new UserActivityEventRecord(now.AddHours(-1), ActivityEventType.HabitPlus, null, null, "Inside"));
        await events.AppendAsync(new UserActivityEventRecord(now.AddHours(1), ActivityEventType.HabitPlus, null, null, "Newer"));

        var range = await events.GetInRangeAsync(now.AddMinutes(-90), now.AddMinutes(30));

        range.Should().ContainSingle().Which.CustomLabel.Should().Be("Inside");
    }

    [Fact]
    public async Task ClearAsync_RemovesOnlyTheCurrentUserEvents()
    {
        var local = new InMemoryActivityEventLocalStore();
        var users = new FakeUserKeys("A@LOCAL");
        using var events = new LocalActivityEventStore(
            local, legacyStore: null, logger: null, new FakeServices(users));

        await events.AppendAsync(new UserActivityEventRecord(
            DateTimeOffset.UtcNow, ActivityEventType.HabitPlus, null, null, "A event"));
        users.Key = "B@LOCAL";
        await events.AppendAsync(new UserActivityEventRecord(
            DateTimeOffset.UtcNow, ActivityEventType.HabitPlus, null, null, "B event"));

        await events.ClearAsync();

        (await events.GetAllAsync()).Should().BeEmpty();
        (await local.ReadAllAsync(ActivityLocalKeys.Events("A@LOCAL"))).Should().ContainSingle()
            .Which.CustomLabel.Should().Be("A event");
    }

    [Fact]
    public async Task GetAllAsync_MigratesTheLegacyDocumentOnce()
    {
        var legacyStore = new MemoryLocalSettingsStore();
        var legacyEvents = new List<UserActivityEventRecord>
        {
            new(DateTimeOffset.UtcNow, ActivityEventType.HabitPlus, null, null, "Legacy event")
        };
        legacyStore.Write(
            ActivityLocalKeys.Events("A@LOCAL"),
            JsonSerializer.Serialize(legacyEvents, JsonDefaults.Api));

        var local = new InMemoryActivityEventLocalStore();
        var users = new FakeUserKeys("A@LOCAL");
        using var events = new LocalActivityEventStore(
            local, legacyStore, logger: null, new FakeServices(users));

        (await events.GetAllAsync()).Should().ContainSingle()
            .Which.CustomLabel.Should().Be("Legacy event");
        legacyStore.Read(ActivityLocalKeys.Events("A@LOCAL")).Should().BeNullOrEmpty();
        (await local.ReadAllAsync(ActivityLocalKeys.Events("A@LOCAL"))).Should().ContainSingle();

        // A second read must not append the migrated event again.
        (await events.GetAllAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task GetAllAsync_MigratesThePreScopingDocumentToTheSignedInUser()
    {
        var legacyStore = new MemoryLocalSettingsStore();
        legacyStore.Write(
            ActivityLocalKeys.LegacyEvents,
            JsonSerializer.Serialize(
                new List<UserActivityEventRecord>
                {
                    new(DateTimeOffset.UtcNow, ActivityEventType.HabitPlus, null, null, "Old global event")
                },
                JsonDefaults.Api));

        var local = new InMemoryActivityEventLocalStore();
        var users = new FakeUserKeys("A@LOCAL");
        using var events = new LocalActivityEventStore(
            local, legacyStore, logger: null, new FakeServices(users));

        (await events.GetAllAsync()).Should().ContainSingle()
            .Which.CustomLabel.Should().Be("Old global event");
        legacyStore.Read(ActivityLocalKeys.LegacyEvents).Should().BeNullOrEmpty();
        (await local.ReadAllAsync(ActivityLocalKeys.LegacyEvents)).Should().BeEmpty();
        (await local.ReadAllAsync(ActivityLocalKeys.Events("A@LOCAL"))).Should().ContainSingle();
    }

    private sealed class FakeUserKeys(string key) : ICurrentUserKeyProvider
    {
        public string? Key { get; set; } = key;

        public Task<string?> GetUserKeyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Key);

        public Task<bool> HasAuthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    private sealed class FakeServices(ICurrentUserKeyProvider users) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(ICurrentUserKeyProvider) ? users : null;
    }

    private sealed class MemoryLocalSettingsStore : ILocalSettingsStore
    {
        private readonly Dictionary<string, string> _values = [];

        public string? Read(string key, string? defaultValue = null) =>
            _values.TryGetValue(key, out var value) ? value : defaultValue;

        public void Write(string key, string value) => _values[key] = value;
    }
}
