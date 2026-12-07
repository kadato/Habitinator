namespace App.Shared.RCL.Services;

/// <summary>Process-local append-only event store used where no durable client database exists.</summary>
public sealed class InMemoryActivityEventLocalStore : IActivityEventLocalStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, List<UserActivityEventRecord>> _events = [with(StringComparer.Ordinal)];

    public Task AppendAsync(string userKey, UserActivityEventRecord record, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_events.TryGetValue(userKey, out var list))
            {
                list = [];
                _events[userKey] = list;
            }

            list.Add(record);
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<UserActivityEventRecord>> ReadAllAsync(string userKey, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<UserActivityEventRecord>>(
                _events.TryGetValue(userKey, out var list) ? [.. list] : []);
        }
    }

    public Task<IReadOnlyList<UserActivityEventRecord>> ReadRangeAsync(
        string userKey,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            IReadOnlyList<UserActivityEventRecord> rows = _events.TryGetValue(userKey, out var list)
                ? [.. list.Where(record => record.OccurredAtUtc >= fromUtc && record.OccurredAtUtc < toUtc)]
                : [];
            return Task.FromResult(rows);
        }
    }

    public Task PruneBeforeAsync(
        string userKey,
        DateTimeOffset cutoffUtc,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_events.TryGetValue(userKey, out var list))
            {
                list.RemoveAll(record => record.OccurredAtUtc < cutoffUtc);
            }
        }

        return Task.CompletedTask;
    }

    public Task ClearAsync(string userKey, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _events.Remove(userKey);
        }

        return Task.CompletedTask;
    }
}
