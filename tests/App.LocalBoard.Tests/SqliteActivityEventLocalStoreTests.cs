using App.LocalBoard.Sqlite;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

namespace App.LocalBoard.Tests;

public sealed class SqliteActivityEventLocalStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "habitinator-activity-tests");
    private readonly List<string> _databasePaths = [];

    [Fact]
    public async Task Append_ReadsBackInEventOrder_AndPartitionsByUser()
    {
        using var store = CreateStore();

        await store.AppendAsync("A", Event(TimeSpan.FromMinutes(2), "A second"));
        await store.AppendAsync("B", Event(TimeSpan.FromMinutes(1), "B first"));
        await store.AppendAsync("A", Event(TimeSpan.FromMinutes(1), "A first"));

        var a = await store.ReadAllAsync("A");
        a.Select(x => x.CustomLabel).Should().Equal("A first", "A second");

        var b = await store.ReadAllAsync("B");
        b.Should().ContainSingle().Which.CustomLabel.Should().Be("B first");
    }

    [Fact]
    public async Task AppendMany_WritesTheWholeBatch()
    {
        using var store = CreateStore();

        await store.AppendManyAsync(
            "A",
            [
                Event(TimeSpan.Zero, "First"),
                Event(TimeSpan.FromMinutes(1), "Second"),
                Event(TimeSpan.FromMinutes(2), "Third")
            ]);

        (await store.ReadAllAsync("A")).Select(x => x.CustomLabel)
            .Should().Equal("First", "Second", "Third");
    }

    [Fact]
    public async Task ReadRange_ReturnsOnlyTheRequestedWindow()
    {
        using var store = CreateStore();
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
        using var store = CreateStore();
        var now = DateTimeOffset.UtcNow;
        await store.AppendAsync("A", new UserActivityEventRecord(now.AddDays(-2), ActivityEventType.HabitPlus, null, null, "Old A"));
        await store.AppendAsync("A", new UserActivityEventRecord(now, ActivityEventType.HabitPlus, null, null, "Fresh A"));
        await store.AppendAsync("B", new UserActivityEventRecord(now.AddDays(-2), ActivityEventType.HabitPlus, null, null, "Old B"));

        await store.PruneBeforeAsync("A", now.AddDays(-1));

        (await store.ReadAllAsync("A")).Select(x => x.CustomLabel).Should().Equal("Fresh A");
        (await store.ReadAllAsync("B")).Select(x => x.CustomLabel).Should().Equal("Old B");
    }

    [Fact]
    public async Task EventsSurvive_A_NewStoreInstance()
    {
        var path = NewDatabasePath();
        using (var first = CreateStore(path))
        {
            await first.AppendAsync("A", Event(TimeSpan.Zero, "Persisted"));
        }

        using var second = CreateStore(path);
        (await second.ReadAllAsync("A")).Should().ContainSingle()
            .Which.CustomLabel.Should().Be("Persisted");
    }

    [Fact]
    public async Task Clear_RemovesOnlyTheRequestedUser()
    {
        using var store = CreateStore();
        await store.AppendAsync("A", Event(TimeSpan.Zero, "A event"));
        await store.AppendAsync("B", Event(TimeSpan.Zero, "B event"));

        await store.ClearAsync("A");

        (await store.ReadAllAsync("A")).Should().BeEmpty();
        (await store.ReadAllAsync("B")).Should().ContainSingle();
    }

    [Fact]
    public async Task StoreCreatesTheTableInAnExistingBoardDatabase()
    {
        var path = NewDatabasePath();
        var board = new SqliteBoardLocalStore(
            new TestLocalBoardDbContextFactory(path),
            NullLogger<SqliteBoardLocalStore>.Instance);
        await board.EnsureReadyAsync();
        board.Dispose();

        using var store = CreateStore(path);
        await store.AppendAsync("A", Event(TimeSpan.Zero, "After board init"));

        (await store.ReadAllAsync("A")).Should().ContainSingle();
    }

    private SqliteActivityEventLocalStore CreateStore() => CreateStore(NewDatabasePath());

    private static SqliteActivityEventLocalStore CreateStore(string databasePath) =>
        new(
            new TestLocalBoardDbContextFactory(databasePath),
            NullLogger<SqliteActivityEventLocalStore>.Instance);

    private string NewDatabasePath()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, $"{Guid.NewGuid():N}.db");
        _databasePaths.Add(path);
        return path;
    }

    private static UserActivityEventRecord Event(TimeSpan offset, string label) =>
        new(DateTimeOffset.UtcNow.Add(offset), ActivityEventType.HabitPlus, null, null, label);

    public void Dispose()
    {
        foreach (var path in _databasePaths)
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var file = path + suffix;
                if (File.Exists(file))
                {
                    File.Delete(file);
                }
            }
        }
    }
}
