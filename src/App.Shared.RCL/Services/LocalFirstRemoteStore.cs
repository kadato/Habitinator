using Microsoft.Extensions.Logging;

namespace App.Shared.RCL.Services;

/// <summary>Key helpers for local-first settings stores.</summary>
public static class LocalFirstRemoteStore
{
    public static string KeyFor(string? email, string prefix) =>
        string.IsNullOrWhiteSpace(email) ? prefix : $"{prefix}_{email}";
}

/// <summary>A remote settings document and the version it was read at.</summary>
public sealed record RemoteSettings<T>(T Value, string? Version);

/// <summary>
///     Coordinates local-first reads with best-effort background refreshes from a remote
///     source. Serializes local writes so a stale background fetch can never overwrite
///     a newer local edit, and observes background failures instead of swallowing them.
/// </summary>
public sealed class LocalFirstRemoteStore<T>(
    Func<string, T> readLocal,
    Action<string, T> writeLocal,
    Func<T, string> serialize,
    ILogger logger,
    Func<string, string?>? readLocalRaw = null) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Func<string, T> _readLocal = readLocal;
    private readonly Action<string, T> _writeLocal = writeLocal;
    private readonly Func<T, string> _serialize = serialize;
    private readonly ILogger _logger = logger;
    private readonly Func<string, string?>? _readLocalRaw = readLocalRaw;

    public T GetLocal(string key)
    {
        return _readLocal(key);
    }

    /// <summary>Persists locally, serialized with other local writes.</summary>
    public async Task WriteLocalAsync(string key, T value, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            _writeLocal(key, value);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Persists locally only when the local raw value still matches <paramref name="expectedRaw"/>.</summary>
    public async Task<bool> WriteLocalIfUnchangedAsync(string key, string? expectedRaw, T value, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var unchanged = _readLocalRaw is not null
                ? string.Equals(_readLocalRaw(key), expectedRaw, StringComparison.Ordinal)
                : expectedRaw is not null && string.Equals(_serialize(_readLocal(key)), expectedRaw, StringComparison.Ordinal);
            if (!unchanged)
            {
                return false;
            }

            _writeLocal(key, value);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    ///     Fetches from the remote in the background and applies the result locally only
    ///     if the local copy has not changed since the fetch started.
    /// </summary>
    public void RefreshInBackground(
        string key,
        T local,
        Func<CancellationToken, Task<RemoteSettings<T>?>> fetchRemote,
        Action<RemoteSettings<T>> onApplied,
        Action? onUpdated,
        CancellationToken cancellationToken)
    {
        var capturedJson = _serialize(local);
        _ = RefreshAsync(key, capturedJson, fetchRemote, onApplied, onUpdated, cancellationToken);
    }

    private async Task RefreshAsync(
        string key,
        string capturedJson,
        Func<CancellationToken, Task<RemoteSettings<T>?>> fetchRemote,
        Action<RemoteSettings<T>> onApplied,
        Action? onUpdated,
        CancellationToken cancellationToken)
    {
        try
        {
            var remote = await fetchRemote(cancellationToken);
            if (remote is null)
            {
                return;
            }

            var remoteJson = _serialize(remote.Value);
            if (remoteJson == capturedJson)
            {
                return;
            }

            var applied = false;
            await _gate.WaitAsync(cancellationToken);
            try
            {
                if (_serialize(_readLocal(key)) == capturedJson)
                {
                    _writeLocal(key, remote.Value);
                    // Run the applied callback inside the gate so a save cannot slip
                    // between the local write and the base-version bookkeeping.
                    onApplied(remote);
                    applied = true;
                }
            }
            finally
            {
                _gate.Release();
            }

            if (applied)
            {
                // Notify outside the gate. Listeners read the local copy, and one
                // may save. A save made inside the gate would deadlock against it.
                onUpdated?.Invoke();
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown or cancellation. Nothing to do.
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Background refresh of local-first settings failed.");
        }
    }

    public void Dispose()
    {
        _gate.Dispose();
    }
}
