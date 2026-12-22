using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

using App.Shared.RCL.Services.Board.Local;

using Microsoft.Extensions.Logging;

namespace App.Shared.RCL.Services;

/// <summary>
///     Reusable base class for local-first settings stores shared by WASM and MAUI: reads return
///     instantly from the local platform store, writes persist locally and best-effort to the server,
///     and background refreshes keep local copies in sync when authenticated.
/// </summary>
public sealed record LocalFirstSettingsOptions<TSettings>(
    string StorageKey,
    string ApiEndpoint,
    Func<string?, TSettings> Deserialize,
    Func<TSettings, string> Serialize,
    JsonTypeInfo<TSettings> TypeInfo);

public abstract class LocalFirstSettingsServiceBase<TSettings> : ISettingsSyncFlush, IDisposable
    where TSettings : class
{
    private const int MaxConflictRetries = 3;

    private readonly IHttpClientFactory _http;
    private readonly IClientSessionProvider _sessionProvider;
    private readonly ILocalSettingsStore _localStore;
    private readonly Func<string?, TSettings> _deserialize;
    private readonly Func<TSettings, string> _serialize;
    private readonly ILogger _logger;
    private readonly LocalFirstRemoteStore<TSettings> _store;
    private readonly string _storageKey;
    private readonly string _apiEndpoint;
    private readonly JsonTypeInfo<TSettings> _jsonTypeInfo;
    private readonly SemaphoreSlim _flushGate = new(1, 1);
    private readonly SemaphoreSlim _stateGate = new(1, 1);
    private readonly Lock _pendingGate = new();
    private readonly Lock _localCacheGate = new();
    private (string Key, string? Raw, TSettings Value)? _localCache;
    private int _saveVersion;
    private DateTime _lastRefreshStartedUtc = DateTime.MinValue;

    public event EventHandler? Changed;

    protected LocalFirstSettingsServiceBase(
        IHttpClientFactory http,
        IClientSessionProvider sessionProvider,
        ILocalSettingsStore localStore,
        ILogger logger,
        LocalFirstSettingsOptions<TSettings> options)
    {
        _http = http;
        _sessionProvider = sessionProvider;
        _localStore = localStore;
        _deserialize = options.Deserialize;
        _serialize = options.Serialize;
        _logger = logger;
        _storageKey = options.StorageKey;
        _apiEndpoint = options.ApiEndpoint;
        _jsonTypeInfo = options.TypeInfo;

        _store = new LocalFirstRemoteStore<TSettings>(
            key => options.Deserialize(localStore.Read(key)),
            (key, settings) => localStore.Write(key, options.Serialize(settings)),
            options.Serialize,
            logger);

        _sessionProvider.Changed += OnSessionChanged;
    }

    private HttpClient Client => _http.CreateClient("api");

    private string GetKey() => LocalFirstRemoteStore.KeyFor(_sessionProvider.Email, _storageKey);

    private string GetPendingKey() => GetKey() + "_pending";

    private string GetPendingEnvelopeKey() => GetKey() + "_pending_v2";

    private string GetBaseKey() => GetKey() + "_base";

    private string GetVersionKey() => GetKey() + "_version";

    private bool IsPaused() => BoardSyncPausePreference.IsPausedIn(_localStore);

    public Task<TSettings> GetAsync(CancellationToken cancellationToken = default) =>
        GetCoreAsync(waitForRemoteIfMissing: true, cancellationToken);

    public Task<TSettings> GetFastAsync(CancellationToken cancellationToken = default) =>
        GetCoreAsync(waitForRemoteIfMissing: false, cancellationToken);

    private (TSettings Value, string? Raw) ReadLocalCached(string key)
    {
        var raw = SafeRead(key);
        lock (_localCacheGate)
        {
            if (_localCache is { } cached
                && string.Equals(cached.Key, key, StringComparison.Ordinal)
                && string.Equals(cached.Raw, raw, StringComparison.Ordinal))
            {
                return (cached.Value, raw);
            }
        }

        var value = _deserialize(raw);
        lock (_localCacheGate)
        {
            _localCache = (key, raw, value);
        }

        return (value, raw);
    }

    private async Task<TSettings> GetCoreAsync(bool waitForRemoteIfMissing, CancellationToken cancellationToken)
    {
        // The session email is part of the local key. Wait for the first auth read,
        // or the client can look up the anonymous key before the sign-in state lands.
        await _sessionProvider.WaitForReadyAsync(cancellationToken);

        var key = GetKey();
        var (localSettings, rawLocal) = ReadLocalCached(key);
        var hasLocal = rawLocal is not null;

        if (!_sessionProvider.IsLoggedIn || _sessionProvider.IsLocalOnly || IsPaused())
        {
            return localSettings;
        }

        if (HasPending())
        {
            _ = FlushPendingInBackgroundAsync();
            return localSettings;
        }

        if (!hasLocal)
        {
            if (!waitForRemoteIfMissing)
            {
                if (DateTime.UtcNow - _lastRefreshStartedUtc >= TimeSpan.FromSeconds(2))
                {
                    _lastRefreshStartedUtc = DateTime.UtcNow;
                    _store.RefreshInBackground(
                        key,
                        localSettings,
                        FetchRemoteAsync,
                        ApplyRemoteSettings,
                        () => Changed?.Invoke(this, EventArgs.Empty),
                        CancellationToken.None);
                }

                return localSettings;
            }

            // No local copy on this device. The server copy is the only real value,
            // so wait for it instead of returning defaults that a later edit would
            // save back over the user's settings.
            var remote = await FetchRemoteAsync(cancellationToken);
            if (remote is not null)
            {
                await _store.WriteLocalAsync(key, remote.Value, cancellationToken);
                ApplyRemoteSettings(remote);
                // A GetFastAsync caller that already returned the defaults
                // waits on Changed. The background refresh discards the
                // remote copy once the local store holds the remote copy.
                // This notification is the only one the caller gets.
                if (_serialize(remote.Value) != _serialize(localSettings))
                {
                    Changed?.Invoke(this, EventArgs.Empty);
                }

                return remote.Value;
            }

            return localSettings;
        }

        if (DateTime.UtcNow - _lastRefreshStartedUtc >= TimeSpan.FromSeconds(2))
        {
            // Several startup consumers read the same settings, so one remote
            // refresh serves them all. A pending local save is newer than
            // anything the server can return, so the code skips the refresh.
            _lastRefreshStartedUtc = DateTime.UtcNow;
            _store.RefreshInBackground(
                key,
                localSettings,
                FetchRemoteAsync,
                ApplyRemoteSettings,
                () => Changed?.Invoke(this, EventArgs.Empty),
                cancellationToken);
        }

        return localSettings;
    }

    public async Task SaveAsync(TSettings settings, CancellationToken cancellationToken = default)
    {
        var key = GetKey();
        await _stateGate.WaitAsync(cancellationToken);
        try
        {
            var previousLocal = _store.GetLocal(key);
            await _store.WriteLocalAsync(key, settings, cancellationToken);

            if (_sessionProvider.IsLoggedIn && !_sessionProvider.IsLocalOnly)
            {
                // Write the change to local storage before returning so a crash
                // cannot lose it. The server write runs in the background.
                lock (_pendingGate)
                {
                    _saveVersion++;
                    PersistPending(settings, previousLocal);
                }
            }
        }
        finally
        {
            _stateGate.Release();
        }

        Changed?.Invoke(this, EventArgs.Empty);

        if (_sessionProvider.IsLoggedIn && !_sessionProvider.IsLocalOnly && !IsPaused())
        {
            _ = FlushPendingInBackgroundAsync();
        }
    }

    private void ApplyRemoteSettings(RemoteSettings<TSettings> remote)
    {
        lock (_pendingGate)
        {
            if (HasPendingUnsafe())
            {
                return;
            }

            WriteBaseUnsafe(remote.Value);
            WriteVersionUnsafe(remote.Version);
        }
    }

    private void PersistPending(TSettings settings, TSettings previousLocal)
    {
        try
        {
            var existing = ReadPendingEnvelopeUnsafe();
            var baseJson = existing?.Base;
            var version = existing?.Version;
            if (baseJson is null)
            {
                baseJson = ReadMeta(GetBaseKey());
                version = ReadMeta(GetVersionKey());
            }

            if (baseJson is null)
            {
                // No server copy has ever been read on this device. The local
                // value is the closest base available, and the write goes out
                // without a precondition.
                baseJson = _serialize(previousLocal);
                version = null;
            }

            WriteEnvelopeUnsafe(baseJson, version, _serialize(settings));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not persist pending settings.");
        }
    }

    private void ClearPendingUnsafe()
    {
        try
        {
            _localStore.Write(GetPendingEnvelopeKey(), string.Empty);
            _localStore.Write(GetPendingKey(), string.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not clear pending settings.");
        }
    }

    private async Task FlushPendingInBackgroundAsync()
    {
        try
        {
            await FlushPendingAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Background settings flush failed.");
        }
    }

    public async Task FlushPendingAsync(CancellationToken cancellationToken = default)
    {
        if (!_sessionProvider.IsLoggedIn || _sessionProvider.IsLocalOnly)
        {
            return;
        }

        await _flushGate.WaitAsync(cancellationToken);
        try
        {
            if (!string.IsNullOrEmpty(SafeRead(GetPendingEnvelopeKey())))
            {
                await FlushEnvelopeAsync(cancellationToken);
                return;
            }

            var legacy = SafeRead(GetPendingKey());
            if (!string.IsNullOrEmpty(legacy))
            {
                await FlushLegacyAsync(legacy, cancellationToken);
            }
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

    private async Task FlushEnvelopeAsync(CancellationToken cancellationToken)
    {
        var key = GetKey();
        var capturedVersion = Volatile.Read(ref _saveVersion);

        for (var attempt = 0; attempt <= MaxConflictRetries; attempt++)
        {
            var envelope = ReadPendingEnvelope();
            if (envelope is null)
            {
                ClearPending();
                return;
            }

            var value = _deserialize(envelope.Value);
            var (status, serverValue, serverVersion) = await SendPutAsync(value, envelope.Version, cancellationToken);

            if (status is HttpStatusCode.OK or HttpStatusCode.NoContent)
            {
                await ApplySavedAsync(key, serverValue ?? value, serverVersion, capturedVersion, cancellationToken);
                return;
            }

            if (status != HttpStatusCode.Conflict || serverValue is null)
            {
                return;
            }

            if (await MergeConflictAsync(key, envelope, value, serverValue, serverVersion, capturedVersion, cancellationToken))
            {
                // A newer local save is waiting. It runs with the server version
                // this merge learned, so stop and let it flush.
                return;
            }
        }

        _logger.LogDebug("Settings merge did not settle after {Attempts} conflict retries.", MaxConflictRetries + 1);
    }

    private PendingEnvelope? ReadPendingEnvelope()
    {
        lock (_pendingGate)
        {
            return ReadPendingEnvelopeUnsafe();
        }
    }

    private void ClearPending()
    {
        lock (_pendingGate)
        {
            ClearPendingUnsafe();
        }
    }

    /// <summary>Merges the pending value into the server document and reports whether a newer local save superseded it.</summary>
    private async Task<bool> MergeConflictAsync(
        string key,
        PendingEnvelope envelope,
        TSettings value,
        TSettings serverValue,
        string? serverVersion,
        int capturedVersion,
        CancellationToken cancellationToken)
    {
        var mergedJson = SettingsThreeWayMerge.Merge(envelope.Base, _serialize(value), _serialize(serverValue));
        if (SettingsThreeWayMerge.AreEqual(mergedJson, _serialize(serverValue)))
        {
            await ApplySavedAsync(key, serverValue, serverVersion, capturedVersion, cancellationToken);
            return true;
        }

        var merged = _deserialize(mergedJson);
        var superseded = false;
        await _stateGate.WaitAsync(cancellationToken);
        try
        {
            lock (_pendingGate)
            {
                superseded = Volatile.Read(ref _saveVersion) != capturedVersion;
                UpdatePendingBaseUnsafe(serverValue, serverVersion, superseded ? null : merged);
            }

            if (!superseded)
            {
                await _store.WriteLocalAsync(key, merged, cancellationToken);
            }
        }
        finally
        {
            _stateGate.Release();
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return superseded;
    }

    private async Task FlushLegacyAsync(string raw, CancellationToken cancellationToken)
    {
        var value = _deserialize(raw);
        var capturedVersion = Volatile.Read(ref _saveVersion);
        var (status, serverValue, serverVersion) = await SendPutAsync(value, null, cancellationToken);
        if (status is not (HttpStatusCode.OK or HttpStatusCode.NoContent))
        {
            return;
        }

        await ApplySavedAsync(GetKey(), serverValue ?? value, serverVersion, capturedVersion, cancellationToken);
    }

    private async Task ApplySavedAsync(
        string key,
        TSettings saved,
        string? version,
        int capturedVersion,
        CancellationToken cancellationToken)
    {
        await _stateGate.WaitAsync(cancellationToken);
        try
        {
            var superseded = Volatile.Read(ref _saveVersion) != capturedVersion;
            lock (_pendingGate)
            {
                if (superseded)
                {
                    // A newer save is queued. Point its base at what the server
                    // accepted so its diff starts from the right document.
                    UpdatePendingBaseUnsafe(saved, version, null);
                }
                else
                {
                    WriteBaseUnsafe(saved);
                    WriteVersionUnsafe(version);
                    ClearPendingUnsafe();
                }
            }

            if (!superseded)
            {
                await _store.WriteLocalAsync(key, saved, cancellationToken);
            }
        }
        finally
        {
            _stateGate.Release();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private async Task<(HttpStatusCode Status, TSettings? Value, string? Version)> SendPutAsync(
        TSettings payload,
        string? version,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, _apiEndpoint)
        {
            Content = JsonContent.Create(payload, _jsonTypeInfo)
        };
        if (!string.IsNullOrEmpty(version))
        {
            request.Headers.TryAddWithoutValidation("If-Match", "\"" + version + "\"");
        }

        using var res = await Client.SendAsync(request, cancellationToken);
        if (res.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.NoContent or HttpStatusCode.Conflict))
        {
            return (res.StatusCode, null, null);
        }

        var returnedVersion = ReadVersionFromResponse(res.Headers.ETag?.Tag);
        if (res.StatusCode == HttpStatusCode.NoContent)
        {
            return (res.StatusCode, null, returnedVersion);
        }

        var raw = await res.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(raw))
        {
            // A 200 without a body still commits the write. Keep the version and
            // let the caller use the document it sent.
            return (res.StatusCode, null, returnedVersion);
        }

        var body = System.Text.Json.JsonSerializer.Deserialize(raw, _jsonTypeInfo);
        return (res.StatusCode, body, returnedVersion);
    }

    private const int RemoteFetchTimeoutSeconds = 10;

    private async Task<RemoteSettings<TSettings>?> FetchRemoteAsync(CancellationToken cancellationToken)
    {
        if (!_sessionProvider.IsLoggedIn)
        {
            return null;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(RemoteFetchTimeoutSeconds));

        using var res = await Client.GetAsync(_apiEndpoint, cts.Token);
        if (!res.IsSuccessStatusCode)
        {
            return null;
        }

        var value = await res.Content.ReadFromJsonAsync(_jsonTypeInfo, cts.Token);
        return value is null
            ? null
            : new RemoteSettings<TSettings>(value, ReadVersionFromResponse(res.Headers.ETag?.Tag));
    }

    public bool HasPending()
    {
        lock (_pendingGate)
        {
            return HasPendingUnsafe();
        }
    }

    private bool HasPendingUnsafe()
    {
        try
        {
            return !string.IsNullOrEmpty(SafeRead(GetPendingEnvelopeKey()))
                   || !string.IsNullOrEmpty(SafeRead(GetPendingKey()));
        }
        catch
        {
            return false;
        }
    }

    private string? SafeRead(string key)
    {
        try
        {
            return _localStore.Read(key);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read local settings key {Key}.", key);
            return null;
        }
    }

    private string? ReadMeta(string key) => SafeRead(key) is { Length: > 0 } value ? value : null;

    private void WriteBaseUnsafe(TSettings settings)
    {
        try
        {
            _localStore.Write(GetBaseKey(), _serialize(settings));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not persist the settings base version.");
        }
    }

    private void WriteVersionUnsafe(string? version)
    {
        try
        {
            _localStore.Write(GetVersionKey(), version ?? string.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not persist the settings version.");
        }
    }

    private PendingEnvelope? ReadPendingEnvelopeUnsafe()
    {
        var raw = SafeRead(GetPendingEnvelopeKey());
        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        try
        {
            var node = JsonNode.Parse(raw) as JsonObject;
            var value = node?["value"]?.ToJsonString();
            if (string.IsNullOrEmpty(value))
            {
                return null;
            }

            return new PendingEnvelope(
                node!["base"]?.ToJsonString(),
                node["version"]?.GetValue<string>(),
                value);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Pending settings envelope is corrupted; treating it as missing.");
            return null;
        }
    }

    private void WriteEnvelopeUnsafe(string? baseJson, string? version, string valueJson)
    {
        try
        {
            var node = new JsonObject
            {
                ["value"] = JsonNode.Parse(valueJson)
            };
            if (baseJson is not null)
            {
                node["base"] = JsonNode.Parse(baseJson);
            }

            if (!string.IsNullOrEmpty(version))
            {
                node["version"] = version;
            }

            _localStore.Write(GetPendingEnvelopeKey(), node.ToJsonString());
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not persist the pending settings envelope.");
        }
    }

    private void UpdatePendingBaseUnsafe(TSettings server, string? version, TSettings? replacement)
    {
        var existing = ReadPendingEnvelopeUnsafe();
        if (existing is null)
        {
            return;
        }

        WriteEnvelopeUnsafe(
            _serialize(server),
            version,
            _serialize(replacement ?? _deserialize(existing.Value)));
    }

    private static string? ReadVersionFromResponse(string? tagged)
    {
        if (string.IsNullOrWhiteSpace(tagged))
        {
            return null;
        }

        var value = tagged.Trim();
        if (value.StartsWith("W/", StringComparison.Ordinal))
        {
            value = value[2..];
        }

        value = value.Trim('"');
        return value.Length == 0 ? null : value;
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _sessionProvider.Changed -= OnSessionChanged;
            _store.Dispose();
            _flushGate.Dispose();
            _stateGate.Dispose();
        }
    }

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        lock (_localCacheGate)
        {
            _localCache = null;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private sealed record PendingEnvelope(string? Base, string? Version, string Value);
}
