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
    /// <summary>How much history stays on the device for offline statistics. The server is the long-range source.</summary>
    private static readonly TimeSpan LocalRetention = TimeSpan.FromDays(400);

    /// <summary>Pruning runs at most this often per process, so an append stays cheap.</summary>
    private static readonly TimeSpan PruneInterval = TimeSpan.FromHours(1);

    private readonly IActivityEventLocalStore _store;
    private readonly bool _ownsStore;
    private readonly ILocalSettingsStore? _legacyStore;
    private readonly IServiceProvider? _services;
    private readonly ILogger<LocalActivityEventStore>? _logger;
    private readonly HashSet<string> _migrated = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, List<UserActivityEventRecord>> _memoryCache = [with(StringComparer.Ordinal)];
    private readonly Lock _migratedGate = new();
    private readonly Lock _cacheGate = new();
    private readonly SemaphoreSlim _migrationLock = new(1, 1);
    private readonly SemaphoreSlim _storeGate = new(1, 1);
    private long _lastPruneTicks;
    private long _version;
    private bool _disposed;

    internal long Version => Volatile.Read(ref _version);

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
        await _storeGate.WaitAsync(cancellationToken);
        try
        {
            await _store.AppendAsync(key, record, cancellationToken);
            await PruneIfDueAsync(key);

            lock (_cacheGate)
            {
                if (_memoryCache.TryGetValue(key, out var cached))
                {
                    cached.Add(record);
                }
                Interlocked.Increment(ref _version);
            }
        }
        finally
        {
            _storeGate.Release();
        }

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
        lock (_cacheGate)
        {
            if (_memoryCache.TryGetValue(key, out var cached))
            {
                return [.. cached];
            }
        }

        await _storeGate.WaitAsync(cancellationToken);
        try
        {
            lock (_cacheGate)
            {
                if (_memoryCache.TryGetValue(key, out var cached))
                {
                    return [.. cached];
                }
            }

            var loaded = await _store.ReadAllAsync(key, cancellationToken);
            lock (_cacheGate)
            {
                _memoryCache[key] = [.. loaded];
            }

            return loaded;
        }
        finally
        {
            _storeGate.Release();
        }
    }

    public async Task<IReadOnlyList<UserActivityEventRecord>> GetInRangeAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        var key = await GetActiveKeyAsync(cancellationToken);
        await EnsureLegacyMigratedAsync(key, cancellationToken);
        lock (_cacheGate)
        {
            if (_memoryCache.TryGetValue(key, out var cached))
            {
                return [.. cached.Where(r => r.OccurredAtUtc >= fromUtc && r.OccurredAtUtc < toUtc)];
            }
        }

        return await _store.ReadRangeAsync(key, fromUtc, toUtc, cancellationToken);
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        var key = await GetActiveKeyAsync(cancellationToken);
        await _storeGate.WaitAsync(cancellationToken);
        try
        {
            await _store.ClearAsync(key, cancellationToken);

            lock (_cacheGate)
            {
                _memoryCache.Remove(key);
                Interlocked.Increment(ref _version);
            }
        }
        finally
        {
            _storeGate.Release();
        }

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
        _storeGate.Dispose();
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
                await _storeGate.WaitAsync(cancellationToken);
                try
                {
                    await _store.AppendManyAsync(key, events, cancellationToken);
                    await PruneIfDueAsync(key);
                }
                finally
                {
                    _storeGate.Release();
                }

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

    private async Task PruneIfDueAsync(string key)
    {
        var now = DateTimeOffset.UtcNow;
        var last = Interlocked.Read(ref _lastPruneTicks);
        if (now.UtcTicks - last < PruneInterval.Ticks)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _lastPruneTicks, now.UtcTicks, last) != last)
        {
            return;
        }

        try
        {
            await _store.PruneBeforeAsync(key, now - LocalRetention, CancellationToken.None);
            lock (_cacheGate)
            {
                _memoryCache.Remove(key);
            }
        }
        catch (Exception ex)
        {
            // A failed prune is harmless. The next append tries again after the interval.
            _logger?.LogDebug(ex, "Pruning the local activity event log failed.");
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
