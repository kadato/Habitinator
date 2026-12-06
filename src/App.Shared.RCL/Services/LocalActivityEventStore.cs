using App.Shared.RCL.Services.Board.Local;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace App.Shared.RCL.Services;

/// <summary>
///     Reads and writes the local activity event log through an append-only store. The legacy
///     single-document JSON log is imported once and then cleared.
/// </summary>
public sealed class LocalActivityEventStore : IActivityEventStore, IDisposable
{
    private readonly IActivityEventLocalStore _store;
    private readonly bool _ownsStore;
    private readonly ILocalSettingsStore? _legacyStore;
    private readonly IServiceProvider? _services;
    private readonly ILogger<LocalActivityEventStore>? _logger;
    private readonly HashSet<string> _migrated = new(StringComparer.Ordinal);
    private readonly Lock _migratedGate = new();
    private readonly SemaphoreSlim _migrationLock = new(1, 1);
    private bool _disposed;

    public LocalActivityEventStore(
        IActivityEventLocalStore? store = null,
        ILocalSettingsStore? legacyStore = null,
        ILogger<LocalActivityEventStore>? logger = null,
        IServiceProvider? services = null)
    {
        _store = store ?? new InMemoryActivityEventLocalStore();
        _ownsStore = store is null;
        _legacyStore = legacyStore;
        _logger = logger;
        _services = services;
    }

    public event EventHandler<UserActivityEventRecord>? Appended;

    public async Task AppendAsync(UserActivityEventRecord record, CancellationToken cancellationToken = default)
    {
        var key = await GetActiveKeyAsync(cancellationToken);
        await EnsureLegacyMigratedAsync(key, cancellationToken);
        await _store.AppendAsync(key, record, cancellationToken);

        try
        {
            Appended?.Invoke(this, record);
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Activity event subscriber failed; continuing with remaining subscribers.");
        }
    }

    public async Task<IReadOnlyList<UserActivityEventRecord>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        var key = await GetActiveKeyAsync(cancellationToken);
        await EnsureLegacyMigratedAsync(key, cancellationToken);
        return await _store.ReadAllAsync(key, cancellationToken);
    }

    public async Task<IReadOnlyList<UserActivityEventRecord>> GetInRangeAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        var all = await GetAllAsync(cancellationToken);
        return [.. all.Where(e => e.OccurredAtUtc >= fromUtc && e.OccurredAtUtc < toUtc)];
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        var key = await GetActiveKeyAsync(cancellationToken);
        await _store.ClearAsync(key, cancellationToken);

        lock (_migratedGate)
        {
            _migrated.Remove(key);
        }

        if (_legacyStore is null)
        {
            return;
        }

        try
        {
            _legacyStore.Write(key, string.Empty);
            if (!string.Equals(key, ActivityLocalKeys.LegacyEvents, StringComparison.Ordinal))
            {
                _legacyStore.Write(ActivityLocalKeys.LegacyEvents, string.Empty);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Clearing the legacy activity event keys failed.");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _migrationLock.Dispose();
        if (_ownsStore && _store is IDisposable disposable)
        {
            disposable.Dispose();
        }

        GC.SuppressFinalize(this);
    }

    private async Task EnsureLegacyMigratedAsync(string key, CancellationToken cancellationToken)
    {
        if (_legacyStore is null || _disposed)
        {
            return;
        }

        lock (_migratedGate)
        {
            if (_migrated.Contains(key))
            {
                return;
            }
        }

        await _migrationLock.WaitAsync(cancellationToken);
        try
        {
            lock (_migratedGate)
            {
                if (_migrated.Contains(key))
                {
                    return;
                }
            }

            List<(string SourceKey, List<UserActivityEventRecord> Events)> batches = [];
            foreach (var sourceKey in LegacySourceKeys(key))
            {
                var events = ReadLegacyEvents(sourceKey);
                if (events.Count > 0)
                {
                    batches.Add((sourceKey, events));
                }
            }

            foreach (var (sourceKey, events) in batches)
            {
                await _store.AppendManyAsync(key, events, cancellationToken);

                try
                {
                    _legacyStore.Write(sourceKey, string.Empty);
                }
                catch (Exception ex)
                {
                    _logger?.LogDebug(ex, "Clearing the migrated activity event key failed.");
                }
            }

            lock (_migratedGate)
            {
                _migrated.Add(key);
            }
        }
        finally
        {
            _migrationLock.Release();
        }
    }

    private List<UserActivityEventRecord> ReadLegacyEvents(string sourceKey)
    {
        if (_legacyStore is null)
        {
            return [];
        }

        string? raw;
        try
        {
            raw = _legacyStore.Read(sourceKey);
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Reading the legacy activity event log failed.");
            return [];
        }

        if (string.IsNullOrEmpty(raw))
        {
            return [];
        }

        try
        {
            return SharedJson.Deserialize<List<UserActivityEventRecord>>(raw) ?? [];
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "The legacy activity event log is corrupted; discarding it.");
            return [];
        }
    }

    private static IEnumerable<string> LegacySourceKeys(string key)
    {
        yield return key;
        if (!string.Equals(key, ActivityLocalKeys.LegacyEvents, StringComparison.Ordinal))
        {
            yield return ActivityLocalKeys.LegacyEvents;
        }
    }

    private async Task<string> GetActiveKeyAsync(CancellationToken cancellationToken)
    {
        string? userKey = null;
        try
        {
            if (_services?.GetService<ICurrentUserKeyProvider>() is { } users)
            {
                userKey = await users.GetUserKeyAsync(cancellationToken);
            }
        }
        catch (Exception ex)
        {
            // A broken identity read must not lose the events. Fall back to the
            // unsigned key and let the next read migrate if the user returns.
            _logger?.LogDebug(ex, "Could not resolve the activity user key.");
        }

        return ActivityLocalKeys.Events(userKey);
    }
}
