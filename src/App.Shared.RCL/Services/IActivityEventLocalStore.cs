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

    Task ClearAsync(string userKey, CancellationToken cancellationToken = default);
}
