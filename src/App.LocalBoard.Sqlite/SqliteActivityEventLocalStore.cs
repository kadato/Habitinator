using App.LocalBoard.Sqlite.Data;
using App.Shared.RCL.Services;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace App.LocalBoard.Sqlite;

/// <summary>
///     Append-only activity event log in the MAUI SQLite database. The table is created on demand
///     so existing installs get it without dropping the board mirror.
/// </summary>
public sealed class SqliteActivityEventLocalStore(
    IDbContextFactory<LocalBoardDbContext> dbFactory,
    ILogger<SqliteActivityEventLocalStore> logger) : IActivityEventLocalStore, IDisposable
{
    private const string CreateTableSql =
        """
        CREATE TABLE IF NOT EXISTS ActivityEvents (
            Id INTEGER NOT NULL CONSTRAINT PK_ActivityEvents PRIMARY KEY AUTOINCREMENT,
            UserKey TEXT NOT NULL,
            OccurredAtUtcTicks INTEGER NOT NULL,
            Json TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS IX_ActivityEvents_UserKey_OccurredAtUtcTicks
            ON ActivityEvents (UserKey, OccurredAtUtcTicks);
        """;

    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private volatile bool _schemaReady;

    public async Task AppendAsync(string userKey, UserActivityEventRecord record, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        db.ActivityEvents.Add(ToRow(userKey, record));
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task AppendManyAsync(
        string userKey,
        IReadOnlyList<UserActivityEventRecord> records,
        CancellationToken cancellationToken = default)
    {
        if (records.Count == 0)
        {
            return;
        }

        await EnsureSchemaAsync(cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        db.ActivityEvents.AddRange(records.Select(record => ToRow(userKey, record)));
        await db.SaveChangesAsync(cancellationToken);
    }

    private static LocalActivityEventRow ToRow(string userKey, UserActivityEventRecord record) =>
        new()
        {
            UserKey = userKey,
            OccurredAtUtcTicks = record.OccurredAtUtc.UtcTicks,
            Json = SharedJson.Serialize(record)
        };

    public async Task<IReadOnlyList<UserActivityEventRecord>> ReadAllAsync(
        string userKey,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var rows = await db.ActivityEvents.AsNoTracking()
            .Where(x => x.UserKey == userKey)
            .OrderBy(x => x.OccurredAtUtcTicks)
            .ThenBy(x => x.Id)
            .Select(x => x.Json)
            .ToListAsync(cancellationToken);

        return DeserializeRows(rows);
    }

    public async Task<IReadOnlyList<UserActivityEventRecord>> ReadRangeAsync(
        string userKey,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var fromTicks = fromUtc.UtcTicks;
        var toTicks = toUtc.UtcTicks;
        var rows = await db.ActivityEvents.AsNoTracking()
            .Where(x => x.UserKey == userKey && x.OccurredAtUtcTicks >= fromTicks && x.OccurredAtUtcTicks < toTicks)
            .OrderBy(x => x.OccurredAtUtcTicks)
            .ThenBy(x => x.Id)
            .Select(x => x.Json)
            .ToListAsync(cancellationToken);

        return DeserializeRows(rows);
    }

    public async Task PruneBeforeAsync(
        string userKey,
        DateTimeOffset cutoffUtc,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var cutoffTicks = cutoffUtc.UtcTicks;
        await db.ActivityEvents
            .Where(x => x.UserKey == userKey && x.OccurredAtUtcTicks < cutoffTicks)
            .ExecuteDeleteAsync(cancellationToken);
    }

    private List<UserActivityEventRecord> DeserializeRows(List<string> rows)
    {
        List<UserActivityEventRecord> events = [with(capacity: rows.Count)];
        foreach (var row in rows)
        {
            try
            {
                var record = SharedJson.Deserialize<UserActivityEventRecord>(row);
                if (record.OccurredAtUtc != default)
                {
                    events.Add(record);
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Skipping a corrupted local activity event row.");
            }
        }

        return events;
    }

    public async Task ClearAsync(string userKey, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await db.ActivityEvents.Where(x => x.UserKey == userKey).ExecuteDeleteAsync(cancellationToken);
    }

    private async Task EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        if (_schemaReady)
        {
            return;
        }

        await _schemaGate.WaitAsync(cancellationToken);
        try
        {
            if (_schemaReady)
            {
                return;
            }

            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            await db.Database.ExecuteSqlRawAsync(CreateTableSql, cancellationToken);
            _schemaReady = true;
        }
        finally
        {
            _schemaGate.Release();
        }
    }

    public void Dispose()
    {
        _schemaGate.Dispose();
        GC.SuppressFinalize(this);
    }
}
