using System.ComponentModel.DataAnnotations;
using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services.Board.Local;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Validation;

namespace App.Shared.RCL.Services.Remote;

public sealed class RemoteUserActivityLogService : IUserActivityLogService, IDisposable
{
    /// <summary>Number of pending events one flush sends at the same time. Each event carries its own id, so the server deduplicates a replay.</summary>
    private const int FlushConcurrency = 6;

    private readonly IHttpClientFactory _http;
    private readonly IActivityStatisticsReader? _statsReader;
    private readonly IActivityEventStore? _eventStore;
    private readonly ILocalSettingsStore? _localStore;
    private readonly IClock? _clock;
    private readonly ICurrentUserKeyProvider? _users;
    private readonly ILogger<RemoteUserActivityLogService>? _logger;
    private readonly SemaphoreSlim _queueGate = new(1, 1);
    private readonly SemaphoreSlim _flushGate = new(1, 1);

    public RemoteUserActivityLogService(
        IHttpClientFactory http,
        IActivityStatisticsReader? statsReader = null,
        IActivityEventStore? eventStore = null,
        ILocalSettingsStore? localStore = null,
        IClock? clock = null,
        ILogger<RemoteUserActivityLogService>? logger = null,
        ICurrentUserKeyProvider? users = null)
    {
        _http = http;
        _statsReader = statsReader;
        _eventStore = eventStore;
        _localStore = localStore;
        _clock = clock;
        _logger = logger;
        _users = users;
    }

    private HttpClient Client => _http.CreateClient("api");

    public async Task LogActivityAsync(
        ActivityEventType eventType,
        Guid? boardItemId,
        int? durationSeconds = null,
        string? itemTitleSnapshot = null,
        CancellationToken cancellationToken = default)
    {
        var record = new UserActivityEventRecord(
            _clock?.UtcNow ?? DateTimeOffset.UtcNow,
            eventType,
            boardItemId,
            durationSeconds,
            itemTitleSnapshot);

        if (_eventStore != null)
        {
            try
            {
                await _eventStore.AppendAsync(record, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Best-effort local activity store failed; remote will be attempted anyway.");
            }
        }

        await PostBestEffortAsync(
            new ActivityLogRequest(eventType, boardItemId, durationSeconds, itemTitleSnapshot, Guid.NewGuid()));
    }

    public async Task LogTimerSessionAsync(
        TimeSpan duration,
        Guid? boardItemId,
        string? customLabel = null,
        CancellationToken cancellationToken = default)
    {
        var sec = (int)Math.Min(int.MaxValue, Math.Max(0, duration.TotalSeconds));
        if (sec == 0)
        {
            return;
        }

        var record = new UserActivityEventRecord(
            _clock?.UtcNow ?? DateTimeOffset.UtcNow,
            ActivityEventType.TimerSession,
            boardItemId,
            sec,
            customLabel);

        if (_eventStore != null)
        {
            try
            {
                await _eventStore.AppendAsync(record, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Best-effort local activity store failed; remote will be attempted anyway.");
            }
        }

        await PostBestEffortAsync(
            new ActivityLogRequest(ActivityEventType.TimerSession, boardItemId, sec, customLabel, Guid.NewGuid()));
    }

    private async Task PostBestEffortAsync(ActivityLogRequest req)
    {
        if (_localStore is null)
        {
            // No durable queue on this platform. Send in the background so the
            // caller is not held up by the network.
            _ = PostDirectInBackgroundAsync(req);
            return;
        }

        // Queue first so the event survives a crash, then drain in the
        // background. The caller returns without waiting for the network.
        await EnqueuePendingAsync(req, CancellationToken.None);
        if (!BoardSyncPausePreference.IsPausedIn(_localStore))
        {
            _ = FlushInBackgroundAsync();
        }
    }

    private async Task FlushInBackgroundAsync()
    {
        try
        {
            await TryFlushPendingAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Activity flush in the background failed. Keeping the queue.");
        }
    }

    private async Task PostDirectInBackgroundAsync(ActivityLogRequest req)
    {
        try
        {
            using var res = await Client.PostAsJsonAsync("api/activity/log", req, SharedJson.Info<ActivityLogRequest>(), CancellationToken.None);
            res.EnsureSuccessStatusCode();
            if (_statsReader is not null)
            {
                await _statsReader.ReconcileAsync(CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Activity log post failed and no local queue is available.");
        }
    }

    private async Task EnqueuePendingAsync(ActivityLogRequest req, CancellationToken cancellationToken)
    {
        if (_localStore == null)
        {
            return;
        }

        await _queueGate.WaitAsync(cancellationToken);
        try
        {
            var key = await GetPendingKeyAsync(cancellationToken);
            var raw = _localStore.Read(key);
            var list = string.IsNullOrEmpty(raw)
                ? []
                : SharedJson.Deserialize<List<ActivityLogRequest>>(raw) ?? [];
            list.Add(req);
            if (list.Count > 1000)
            {
                list.RemoveRange(0, list.Count - 1000);
            }

            _localStore.Write(key, SharedJson.Serialize(list));
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Enqueueing pending activity request failed; the event is dropped.");
        }
        finally
        {
            _queueGate.Release();
        }
    }

    public async Task<int> GetPendingCountAsync(CancellationToken cancellationToken = default)
    {
        if (_localStore == null)
        {
            return 0;
        }

        await _queueGate.WaitAsync(cancellationToken);
        try
        {
            try
            {
                var key = await GetPendingKeyAsync(cancellationToken);
                var raw = _localStore.Read(key);
                if (string.IsNullOrEmpty(raw))
                {
                    return 0;
                }

                var list = SharedJson.Deserialize<List<ActivityLogRequest>>(raw);
                return list?.Count ?? 0;
            }
            catch
            {
                return 0;
            }
        }
        finally
        {
            _queueGate.Release();
        }
    }

    public async Task TryFlushPendingAsync(CancellationToken cancellationToken = default)
    {
        await _flushGate.WaitAsync(cancellationToken);
        try
        {
            await FlushPendingCoreAsync(cancellationToken);
        }
        finally
        {
            try
            {
                _flushGate.Release();
            }
            catch (ObjectDisposedException)
            {
                // Shutdown disposed the gate while a flush was running.
            }
        }
    }

    private async Task FlushPendingCoreAsync(CancellationToken cancellationToken)
    {
        if (_localStore == null)
        {
            return;
        }

        var key = await GetPendingKeyAsync(cancellationToken);
        List<ActivityLogRequest> batch;
        await _queueGate.WaitAsync(cancellationToken);
        try
        {
            try
            {
                var raw = _localStore.Read(key);
                if (string.IsNullOrEmpty(raw))
                {
                    return;
                }

                batch = SharedJson.Deserialize<List<ActivityLogRequest>>(raw) ?? [];
                if (batch.Count == 0)
                {
                    return;
                }
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Pending activity queue is corrupted; treating as empty.");
                return;
            }

            // Take the batch out of the queue while it is in flight. Requests enqueued during the
            // flush land after it, and the failed tail is put back in front of them below.
            _localStore.Write(key, "");
        }
        finally
        {
            _queueGate.Release();
        }

        // A session change during the flush must not post one account's events under
        // another account's token. Put the batch back on its original key and stop.
        if (!await StillSameUserAsync(key))
        {
            await RestorePendingAsync(key, batch);
            return;
        }

        // Send the backlog together. Sending one request per event would make a
        // long offline queue wait minutes on the first sync.
        var results = new bool[batch.Count];
        var nextIndex = -1;
        var stop = 0;

        async Task SendOneAsync()
        {
            while (Volatile.Read(ref stop) == 0)
            {
                var i = Interlocked.Increment(ref nextIndex);
                if (i >= batch.Count)
                {
                    return;
                }

                if (!await StillSameUserAsync(key))
                {
                    results[i] = false;
                    Interlocked.Exchange(ref stop, 1);
                    return;
                }

                try
                {
                    using var res = await Client.PostAsJsonAsync("api/activity/log", batch[i], SharedJson.Info<ActivityLogRequest>(), cancellationToken);
                    res.EnsureSuccessStatusCode();
                    results[i] = true;
                }
                catch (Exception ex)
                {
                    results[i] = false;
                    Interlocked.Exchange(ref stop, 1);
                    _logger?.LogDebug(ex, "Activity flush failed. Keeping this entry and the unsent entries pending.");
                    return;
                }
            }
        }

        var workers = Math.Min(FlushConcurrency, batch.Count);
        await Task.WhenAll(Enumerable.Range(0, workers).Select(_ => SendOneAsync()));

        if (results.Any(success => success) && _statsReader is not null)
        {
            try
            {
                await _statsReader.ReconcileAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Activity statistics cursor reconcile failed after a flush.");
            }
        }

        if (results.All(success => success))
        {
            return;
        }

        var failed = new List<ActivityLogRequest>();
        for (var i = 0; i < batch.Count; i++)
        {
            if (!results[i])
            {
                failed.Add(batch[i]);
            }
        }

        await RestorePendingAsync(key, failed);
    }

    /// <summary>Clears queued activity for the signed-in user. The host calls it on explicit logout.</summary>
    public async Task ClearLocalAsync(CancellationToken cancellationToken = default)
    {
        if (_localStore == null)
        {
            return;
        }

        // Wait for an in-flight flush so it cannot restore a batch after the clear.
        await _flushGate.WaitAsync(cancellationToken);
        try
        {
            var key = await GetPendingKeyAsync(cancellationToken);
            _localStore.Write(key, "");
            if (!string.Equals(key, ActivityLocalKeys.LegacyPending, StringComparison.Ordinal))
            {
                _localStore.Write(ActivityLocalKeys.LegacyPending, "");
            }
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Clearing pending activity failed.");
        }
        finally
        {
            try
            {
                _flushGate.Release();
            }
            catch (ObjectDisposedException)
            {
                // Shutdown disposed the gate while the clear was running.
            }
        }
    }

    private async Task<string> GetPendingKeyAsync(CancellationToken cancellationToken)
    {
        string? userKey = null;
        if (_users is not null)
        {
            try
            {
                userKey = await _users.GetUserKeyAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Could not resolve the activity user key.");
            }
        }

        return ActivityLocalKeys.Pending(userKey);
    }

    private async Task<bool> StillSameUserAsync(string key)
    {
        try
        {
            return string.Equals(await GetPendingKeyAsync(CancellationToken.None), key, StringComparison.Ordinal);
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Could not verify the activity user before a flush.");
            return false;
        }
    }

    /// <summary>Writes failed events back in front of anything queued for the same user during the flush.</summary>
    private async Task RestorePendingAsync(string key, List<ActivityLogRequest> failed)
    {
        if (_localStore == null || failed.Count == 0)
        {
            return;
        }

        await _queueGate.WaitAsync(CancellationToken.None);
        try
        {
            var raw = _localStore.Read(key);
            var newer = string.IsNullOrEmpty(raw)
                ? []
                : SharedJson.Deserialize<List<ActivityLogRequest>>(raw) ?? [];
            _localStore.Write(key, SharedJson.Serialize(failed.Concat(newer).ToList()));
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Persisting the remaining pending activity queue failed.");
        }
        finally
        {
            _queueGate.Release();
        }
    }

    public void Dispose()
    {
        _queueGate.Dispose();
        _flushGate.Dispose();
    }
}

[ValidatableType]
public sealed record ActivityLogRequest(
    ActivityEventType EventType,
    Guid? BoardItemId,
    [Range(0, 86400)] int? DurationSeconds,
    [StringLength(200)] string? CustomLabel,
    Guid EventId = default);
