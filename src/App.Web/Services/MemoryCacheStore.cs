using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

using Microsoft.Extensions.Caching.Memory;

namespace App.Web.Services;

public sealed class MemoryCacheStore<TValue>(IMemoryCache cache, string keyPrefix, TimeSpan ttl)
    where TValue : class
{
    private readonly ConcurrentDictionary<Guid, Lazy<Task<TValue>>> _inflight = new();
    private readonly ConcurrentDictionary<Guid, long> _generations = new();

    public bool TryGet(Guid key, [MaybeNullWhen(false)] out TValue value)
    {
        if (cache.TryGetValue(CacheKey(key), out var found) && found is TValue typed)
        {
            value = typed;
            return true;
        }

        value = null;
        return false;
    }

    public void Set(Guid key, TValue value) => cache.Set(CacheKey(key), value, ttl);

    public void Invalidate(Guid key)
    {
        cache.Remove(CacheKey(key));
        _generations.AddOrUpdate(key, 1, static (_, current) => current + 1);
        _inflight.TryRemove(key, out _);
    }

    /// <summary>
    ///     Returns a valid cached value, or runs the factory once for concurrent misses
    ///     on the same key. The generation check stops a load that started before
    ///     <see cref="Invalidate" /> from writing its stale value afterward.
    /// </summary>
    public async Task<(TValue Value, bool CacheHit)> GetOrCreateAsync(
        Guid key,
        Func<TValue, bool>? isValid,
        Func<CancellationToken, Task<TValue>> factory,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (TryGet(key, out var existing) && (isValid is null || isValid(existing)))
        {
            return (existing, true);
        }

        while (true)
        {
            if (TryGet(key, out existing) && (isValid is null || isValid(existing)))
            {
                return (existing, true);
            }

            var gen = _generations.GetValueOrDefault(key);
            var created = new Lazy<Task<TValue>>(
                () => LoadAndStoreAsync(key, gen, factory),
                LazyThreadSafetyMode.ExecutionAndPublication);
            var active = _inflight.GetOrAdd(key, created);
            try
            {
                var value = await active.Value.WaitAsync(cancellationToken);
                if (isValid is null || isValid(value) || !ReferenceEquals(active, created))
                {
                    return (value, !ReferenceEquals(active, created));
                }

                return (value, false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch when (!ReferenceEquals(active, created))
            {
                // Another caller's load faulted. Loop and start a fresh attempt.
                _inflight.TryRemove(new KeyValuePair<Guid, Lazy<Task<TValue>>>(key, active));
            }
        }
    }

    private async Task<TValue> LoadAndStoreAsync(
        Guid key,
        long expectedGeneration,
        Func<CancellationToken, Task<TValue>> factory)
    {
        try
        {
            var value = await factory(CancellationToken.None);
            if (_generations.GetValueOrDefault(key) == expectedGeneration)
            {
                Set(key, value);
            }

            return value;
        }
        finally
        {
            // Only remove our own entry if it is still the active one.
            if (_inflight.TryGetValue(key, out var current) && current.IsValueCreated)
            {
                _inflight.TryRemove(new KeyValuePair<Guid, Lazy<Task<TValue>>>(key, current));
            }
        }
    }

    private string CacheKey(Guid key) => keyPrefix + key;
}
