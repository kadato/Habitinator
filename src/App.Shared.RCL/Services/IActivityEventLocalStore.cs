namespace App.Shared.RCL.Services;

/// <summary>
///     Append-only persistence for local activity events. Each host backs this with its own
///     database: IndexedDB on the web, SQLite in MAUI. Rows are partitioned by user key.
/// </summary>
public interface IActivityEventLocalStore
{
    Task AppendAsync(string userKey, UserActivityEventRecord record, CancellationToken cancellationToken = default);

    /// <summary>Appends many events. A store that can batch overrides this to commit them together.</summary>
    async Task AppendManyAsync(
        string userKey,
        IReadOnlyList<UserActivityEventRecord> records,
        CancellationToken cancellationToken = default)
    {
        foreach (var record in records)
        {
            await AppendAsync(userKey, record, cancellationToken);
        }
    }

    Task<IReadOnlyList<UserActivityEventRecord>> ReadAllAsync(string userKey, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Reads events in [fromUtc, toUtc). Stores with an index override this so the
    ///     statistics page does not have to load the full log to show one period.
    /// </summary>
    async Task<IReadOnlyList<UserActivityEventRecord>> ReadRangeAsync(
        string userKey,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        var all = await ReadAllAsync(userKey, cancellationToken);
        return [.. all.Where(record => record.OccurredAtUtc >= fromUtc && record.OccurredAtUtc < toUtc)];
    }

    /// <summary>
    ///     Drops events older than <paramref name="cutoffUtc" />. The server remains the
    ///     long-range source once an event is out of the local retention window.
    /// </summary>
    Task PruneBeforeAsync(string userKey, DateTimeOffset cutoffUtc, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    Task ClearAsync(string userKey, CancellationToken cancellationToken = default);
}
