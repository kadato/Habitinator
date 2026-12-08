using App.Shared.RCL.Services;

using Microsoft.JSInterop;

namespace App.Web.Client.Services;

/// <summary>
///     Append-only activity event log in IndexedDB. Each event is stored as a JSON string,
///     so the C# model stays the single definition of its shape.
/// </summary>
public sealed class IndexedDbActivityEventLocalStore : IActivityEventLocalStore, IDisposable
{
    private const string StoreScript = "_content/App.Shared.RCL/js/activityLocalStore.js";

    private readonly IJSRuntime _js;
    private readonly ILogger<IndexedDbActivityEventLocalStore> _logger;
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private volatile bool _loaded;

    public IndexedDbActivityEventLocalStore(IJSRuntime js, ILogger<IndexedDbActivityEventLocalStore> logger)
    {
        _js = js;
        _logger = logger;
    }

    public async Task AppendAsync(string userKey, UserActivityEventRecord record, CancellationToken cancellationToken = default)
    {
        await EnsureScriptAsync(cancellationToken);
        await _js.InvokeVoidAsync(
            "habActivityStore.append",
            cancellationToken,
            userKey,
            SharedJson.Serialize(record),
            record.OccurredAtUtc.ToUnixTimeMilliseconds());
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

        await EnsureScriptAsync(cancellationToken);
        List<UserActivityEventRecord> payload = records as List<UserActivityEventRecord> ?? [.. records];
        await _js.InvokeVoidAsync(
            "habActivityStore.appendMany",
            cancellationToken,
            userKey,
            SharedJson.Serialize(payload));
    }

    public async Task<IReadOnlyList<UserActivityEventRecord>> ReadAllAsync(string userKey, CancellationToken cancellationToken = default)
    {
        await EnsureScriptAsync(cancellationToken);
        var rows = await _js.InvokeAsync<string[]?>("habActivityStore.readAll", cancellationToken, userKey);
        return DeserializeRows(rows);
    }

    public async Task<IReadOnlyList<UserActivityEventRecord>> ReadRangeAsync(
        string userKey,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        await EnsureScriptAsync(cancellationToken);
        var rows = await _js.InvokeAsync<string[]?>(
            "habActivityStore.readRange",
            cancellationToken,
            userKey,
            fromUtc.ToUnixTimeMilliseconds(),
            toUtc.ToUnixTimeMilliseconds());
        return DeserializeRows(rows);
    }

    public async Task PruneBeforeAsync(
        string userKey,
        DateTimeOffset cutoffUtc,
        CancellationToken cancellationToken = default)
    {
        await EnsureScriptAsync(cancellationToken);
        await _js.InvokeVoidAsync(
            "habActivityStore.pruneBefore",
            cancellationToken,
            userKey,
            cutoffUtc.ToUnixTimeMilliseconds());
    }

    private List<UserActivityEventRecord> DeserializeRows(string[]? rows)
    {
        if (rows is null || rows.Length == 0)
        {
            return [];
        }

        List<UserActivityEventRecord> events = [with(capacity: rows.Length)];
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
                _logger.LogDebug(ex, "Skipping a corrupted local activity event row.");
            }
        }

        return events;
    }

    public async Task ClearAsync(string userKey, CancellationToken cancellationToken = default)
    {
        await EnsureScriptAsync(cancellationToken);
        await _js.InvokeVoidAsync("habActivityStore.clear", cancellationToken, userKey);
    }

    private async Task EnsureScriptAsync(CancellationToken cancellationToken)
    {
        if (_loaded)
        {
            return;
        }

        await _loadGate.WaitAsync(cancellationToken);
        try
        {
            if (_loaded)
            {
                return;
            }

            await _js.InvokeVoidAsync("habitinatorLoadScript", cancellationToken, StoreScript);
            _loaded = true;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    public void Dispose()
    {
        _loadGate.Dispose();
        GC.SuppressFinalize(this);
    }
}
