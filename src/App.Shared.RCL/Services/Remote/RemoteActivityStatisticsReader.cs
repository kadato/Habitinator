using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

using Microsoft.Extensions.Logging;

namespace App.Shared.RCL.Services.Remote;

public sealed class RemoteActivityStatisticsReader : IActivityStatisticsReader
{
    private const string StatsOverviewCacheKeyPrefix = "habitinator_stats_overview_cache_v2";
    private const int MaxCacheEntries = 120;
    private const string StatsPersistentPrefix = "habitinator_stats_v3_";
    private const string StatsIndexKey = "habitinator_stats_index_v3";
    private const string OverviewEndpoint = "api/activity/overview";
    private readonly IHttpClientFactory _http;
    private readonly ILocalSettingsStore? _localStore;
    private readonly ILogger<RemoteActivityStatisticsReader>? _logger;
    private readonly ConcurrentDictionary<string, (object? Value, DateTime ExpiresAtUtc)> _cache = new();
    private static readonly TimeSpan DefaultCacheTtl = TimeSpan.FromSeconds(60);

    public RemoteActivityStatisticsReader(
        IHttpClientFactory http,
        ILocalSettingsStore? localStore = null,
        ILogger<RemoteActivityStatisticsReader>? logger = null)
    {
        _http = http;
        _localStore = localStore;
        _logger = logger;
        if (_localStore != null)
        {
            var raw = _localStore.Read(StatsOverviewCacheKeyPrefix);
            if (!string.IsNullOrEmpty(raw))
            {
                try
                {
                    var cached = SharedJson.Deserialize<ActivityOverviewDto>(raw);
                    if (cached != null)
                    {
                        // Serve the persisted copy for instant paint and offline fallback,
                        // but mark it expired so an online load always refreshes it.
                        var defaultPath = OverviewEndpoint;
                        SetCache(defaultPath, cached, DateTime.MinValue);
                        SetCache($"{defaultPath}?period={DailyGraphPeriods.Rolling370Days}", cached, DateTime.MinValue);
                    }
                }
                catch
                {
                    // Ignore corrupted local cache
                }
            }
        }
    }

    private HttpClient Client => _http.CreateClient("api");

    public async Task<ActivityOverviewDto> GetOverviewAsync(string? periodKey, string? tag = null,
        CancellationToken cancellationToken = default)
    {
        var path = OverviewEndpoint + BuildActivityQuery(periodKey, tag);
        var result = await GetJsonCachedOrThrowAsync(path, DefaultCacheTtl, SharedJson.Info<ActivityOverviewDto>(), cancellationToken);
        WritePersistent(path, result, SharedJson.Info<ActivityOverviewDto>());
        if (_localStore != null && (string.IsNullOrEmpty(periodKey) || string.Equals(periodKey, DailyGraphPeriods.Rolling370Days, StringComparison.Ordinal)) && string.IsNullOrEmpty(tag))
        {
            try
            {
                _localStore.Write(StatsOverviewCacheKeyPrefix, SharedJson.Serialize(result));
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Stats overview cache write failed; continuing without persisting.");
            }
        }

        return result;
    }

    public async Task<ActivityDashboardDto> GetDashboardAsync(string? periodKey, string? tag = null,
        CancellationToken cancellationToken = default)
    {
        var path = "api/activity/dashboard" + BuildActivityQuery(periodKey, tag);
        var result = await GetJsonCachedOrThrowAsync(path, DefaultCacheTtl, SharedJson.Info<ActivityDashboardDto>(), cancellationToken);
        WritePersistent(path, result, SharedJson.Info<ActivityDashboardDto>());
        return result;
    }

    public async Task<DailyContributionsViewDto> GetDailyContributionsAsync(string? periodKey, string? tag = null,
        CancellationToken cancellationToken = default)
    {
        var path = "api/activity/daily-contributions" + BuildActivityQuery(periodKey, tag);
        var result = await GetJsonCachedOrThrowAsync(path, DefaultCacheTtl, SharedJson.Info<DailyContributionsViewDto>(), cancellationToken);
        WritePersistent(path, result, SharedJson.Info<DailyContributionsViewDto>());
        return result;
    }

    public async Task<HabitContributionsViewDto> GetHabitContributionsAsync(string? periodKey, string? tag = null,
        CancellationToken cancellationToken = default)
    {
        var path = "api/activity/habit-contributions" + BuildActivityQuery(periodKey, tag);
        var result = await GetJsonCachedOrThrowAsync(path, DefaultCacheTtl, SharedJson.Info<HabitContributionsViewDto>(), cancellationToken);
        WritePersistent(path, result, SharedJson.Info<HabitContributionsViewDto>());
        return result;
    }

    public async Task<ActivityDayDetailDto> GetActivityDayDetailAsync(DateOnly day, string? tag = null,
        CancellationToken cancellationToken = default)
    {
        var s = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var path = "api/activity/day?date=" + Uri.EscapeDataString(s) +
                   (string.IsNullOrEmpty(tag) ? string.Empty : "&tag=" + Uri.EscapeDataString(tag));
        var result = await GetJsonCachedOrThrowAsync(path, DefaultCacheTtl, SharedJson.Info<ActivityDayDetailDto>(), cancellationToken);
        WritePersistent(path, result, SharedJson.Info<ActivityDayDetailDto>());
        return result;
    }

    public void InvalidateCache()
    {
        _cache.Clear();
        ClearPersistentStore();
    }

    private void ClearPersistentStore()
    {
        if (_localStore == null)
        {
            return;
        }

        try
        {
            _localStore.Write(StatsOverviewCacheKeyPrefix, "");
            var indexRaw = _localStore.Read(StatsIndexKey);
            if (string.IsNullOrEmpty(indexRaw))
            {
                return;
            }

            var keys = SharedJson.Deserialize<HashSet<string>>(indexRaw);
            if (keys == null)
            {
                return;
            }

            foreach (var k in keys)
            {
                SafeWriteStore(k, "");
            }

            _localStore.Write(StatsIndexKey, "");
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Stats index reset write failed; continuing without persisting.");
        }
    }

    private void SafeWriteStore(string key, string value)
    {
        try
        {
            _localStore?.Write(key, value);
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Best-effort stats store write failed.");
        }
    }

    public void InvalidateForTags(IEnumerable<string>? tags)
    {
        var tagSet = BuildTagSet(tags);
        var hasTags = tagSet.Count > 0;

        // Remove only entries whose tag filter intersects with the changed item tags, or tag == null (all)
        foreach (var key in _cache.Keys.ToList())
        {
            var cachedTag = ExtractTagFromRequestUri(key);
            if (ShouldInvalidateForTag(cachedTag, tagSet, hasTags))
            {
                _cache.TryRemove(key, out _);
                RemovePersistentForRequestUri(key);
            }
        }

        // Also handle legacy overview key
        if (_localStore != null && !hasTags)
        {
            SafeWriteStore(StatsOverviewCacheKeyPrefix, "");
        }
    }

    private static HashSet<string> BuildTagSet(IEnumerable<string>? tags)
    {
#pragma warning disable IDE0028 // Collection initialization can be simplified - comparer required, collection expression would lose OrdinalIgnoreCase
        var tagSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
#pragma warning restore IDE0028
        if (tags == null)
        {
            return tagSet;
        }

        foreach (var t in tags)
        {
            foreach (var parsed in App.Shared.RCL.Models.BoardTagUtil.ParseTags(t))
            {
                tagSet.Add(parsed);
            }
        }

        return tagSet;
    }

    public void InvalidateForItem(App.Shared.RCL.Models.BoardItem item)
    {
        InvalidateForTags(App.Shared.RCL.Models.BoardTagUtil.ParseTags(item.Tags));
    }

    private static string? ExtractTagFromRequestUri(string requestUri)
    {
        var qIdx = requestUri.IndexOf('?');
        if (qIdx < 0)
        {
            return null;
        }

        var query = requestUri[qIdx..];
        if (query.StartsWith('?'))
        {
            query = query[1..];
        }

        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2 && kv[0] == "tag")
            {
                return Uri.UnescapeDataString(kv[1]);
            }
        }

        return null;
    }

    private static bool ShouldInvalidateForTag(string? cachedTag, HashSet<string> itemTags, bool hasTags)
    {
        if (string.IsNullOrEmpty(cachedTag))
        {
            // Cached entry is for all tags, any item change affects it
            return true;
        }

        if (!hasTags)
        {
            // Item has no tags, it never appears in tag-filtered views
            return false;
        }

        var cachedTags = new HashSet<string>(App.Shared.RCL.Models.BoardTagUtil.ParseTags(cachedTag), StringComparer.OrdinalIgnoreCase);
        return cachedTags.Overlaps(itemTags);
    }

    private void RemovePersistentForRequestUri(string requestUri)
    {
        if (_localStore == null)
        {
            return;
        }

        try
        {
            var key = PersistentKey(requestUri);
            _localStore.Write(key, "");
            var indexRaw = _localStore.Read(StatsIndexKey);
            if (!string.IsNullOrEmpty(indexRaw))
            {
                var index = SharedJson.Deserialize<HashSet<string>>(indexRaw);
                if (index != null && index.Remove(key))
                {
                    _localStore.Write(StatsIndexKey, SharedJson.Serialize(index));
                }
            }
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Removing stale persistent stats entry failed; it will be retried.");
        }
    }

    internal int CacheEntryCount => _cache.Count;

    public bool TryGetCachedOverview(string? periodKey, string? tag, out ActivityOverviewDto? overview)
    {
        var path = OverviewEndpoint + BuildActivityQuery(periodKey, tag);
        if (_cache.TryGetValue(path, out var entry) && entry.Value is ActivityOverviewDto cached)
        {
            // Return even if expired as stale fallback for offline
            overview = cached;
            return true;
        }

        if ((string.IsNullOrEmpty(periodKey) || string.Equals(periodKey, DailyGraphPeriods.Rolling370Days, StringComparison.Ordinal)) &&
            string.IsNullOrEmpty(tag) &&
            _cache.TryGetValue(OverviewEndpoint, out var defaultEntry) && defaultEntry.Value is ActivityOverviewDto defaultCached)
        {
            overview = defaultCached;
            return true;
        }

        if (TryReadPersistent(path, out ActivityOverviewDto? persisted, SharedJson.Info<ActivityOverviewDto>()) && persisted != null)
        {
            overview = persisted;
            SetCache(path, persisted, DateTime.MinValue);
            return true;
        }

        if (TryReadLegacyOverview(periodKey, tag, out overview) && overview != null)
        {
            SetCache(path, overview, DateTime.MinValue);
            return true;
        }

        overview = null;
        return false;
    }

    public bool TryGetCachedDashboard(string? periodKey, string? tag, out ActivityDashboardDto? dashboard)
    {
        var path = "api/activity/dashboard" + BuildActivityQuery(periodKey, tag);
        if (_cache.TryGetValue(path, out var entry) && entry.Value is ActivityDashboardDto cached)
        {
            dashboard = cached;
            return true;
        }

        if (TryReadPersistent(path, out ActivityDashboardDto? persisted, SharedJson.Info<ActivityDashboardDto>()) && persisted != null)
        {
            dashboard = persisted;
            SetCache(path, persisted, DateTime.MinValue);
            return true;
        }

        // A cached overview already holds the dashboard.
        // The method reuses it for the hero heatmap.
        if (TryGetCachedOverview(periodKey, tag, out var overview) && overview?.Dashboard is not null)
        {
            dashboard = overview.Dashboard;
            SetCache(path, dashboard, DateTime.MinValue);
            return true;
        }

        dashboard = null;
        return false;
    }

    public bool TryGetCachedDailyContributions(string? periodKey, string? tag, out DailyContributionsViewDto? view)
    {
        var path = "api/activity/daily-contributions" + BuildActivityQuery(periodKey, tag);
        if (_cache.TryGetValue(path, out var entry) && entry.Value is DailyContributionsViewDto cached)
        {
            view = cached;
            return true;
        }

        if (TryReadPersistent(path, out DailyContributionsViewDto? persisted, SharedJson.Info<DailyContributionsViewDto>()) && persisted != null)
        {
            view = persisted;
            SetCache(path, persisted, DateTime.MinValue);
            return true;
        }

        if (TryGetCachedOverview(periodKey, tag, out var overview) && overview?.DailyContributions is not null)
        {
            view = overview.DailyContributions;
            SetCache(path, view, DateTime.MinValue);
            return true;
        }

        view = null;
        return false;
    }

    public bool TryGetCachedHabitContributions(string? periodKey, string? tag, out HabitContributionsViewDto? view)
    {
        var path = "api/activity/habit-contributions" + BuildActivityQuery(periodKey, tag);
        if (_cache.TryGetValue(path, out var entry) && entry.Value is HabitContributionsViewDto cached)
        {
            view = cached;
            return true;
        }

        if (TryReadPersistent(path, out HabitContributionsViewDto? persisted, SharedJson.Info<HabitContributionsViewDto>()) && persisted != null)
        {
            view = persisted;
            SetCache(path, persisted, DateTime.MinValue);
            return true;
        }

        if (TryGetCachedOverview(periodKey, tag, out var overview) && overview?.HabitContributions is not null)
        {
            view = overview.HabitContributions;
            SetCache(path, view, DateTime.MinValue);
            return true;
        }

        view = null;
        return false;
    }

    private bool TryReadLegacyOverview(string? periodKey, string? tag, out ActivityOverviewDto? overview)
    {
        overview = null;
        var isDefault = string.IsNullOrEmpty(periodKey) || string.Equals(periodKey, DailyGraphPeriods.Rolling370Days, StringComparison.Ordinal);
        if (_localStore == null || !isDefault || !string.IsNullOrEmpty(tag))
        {
            return false;
        }

        var raw = _localStore.Read(StatsOverviewCacheKeyPrefix);
        if (string.IsNullOrEmpty(raw))
        {
            return false;
        }

        try
        {
            overview = SharedJson.Deserialize<ActivityOverviewDto>(raw);
            return overview != null;
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Cached stats overview is corrupted; ignoring it.");
            return false;
        }
    }

    private static string PersistentKey(string requestUri)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(requestUri));
        return $"{StatsPersistentPrefix}{Convert.ToHexString(hash)[..16]}";
    }

    private void WritePersistent<T>(string requestUri, T value, JsonTypeInfo<T> jsonTypeInfo) where T : class
    {
        if (_localStore == null)
        {
            return;
        }

        try
        {
            var key = PersistentKey(requestUri);
            var json = JsonSerializer.Serialize(value, jsonTypeInfo);
            _localStore.Write(key, json);
            var indexRaw = _localStore.Read(StatsIndexKey);
            var index = string.IsNullOrEmpty(indexRaw)
                ? []
                : SharedJson.Deserialize<HashSet<string>>(indexRaw) ?? [];
            if (index.Add(key))
            {
                _localStore.Write(StatsIndexKey, SharedJson.Serialize(index));
            }
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Persistent stats cache write failed; continuing without persisting.");
        }
    }

    private bool TryReadPersistent<T>(string requestUri, out T? value, JsonTypeInfo<T> jsonTypeInfo) where T : class
    {
        value = default;
        if (_localStore == null)
        {
            return false;
        }

        try
        {
            var key = PersistentKey(requestUri);
            var raw = _localStore.Read(key);
            if (string.IsNullOrEmpty(raw))
            {
                return false;
            }

            var des = JsonSerializer.Deserialize(raw, jsonTypeInfo);
            if (des is not null)
            {
                value = des;
                return true;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Persistent stats cache read failed; treating as a miss.");
        }

        return false;
    }

    private static bool IsOfflineException(Exception ex)
    {
        if (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return true;
        }

        if (ex is InvalidOperationException ioe && ioe.InnerException is HttpRequestException)
        {
            return true;
        }

        // Treat any InvalidOperationException that is not auth-related as offline
        if (ex is InvalidOperationException ioe2 && !ioe2.Message.Contains("Sign in required", StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    private static string BuildActivityQuery(string? periodKey, string? tag)
    {
        var q = new List<string>();
        if (!string.IsNullOrEmpty(periodKey) && !string.Equals(periodKey, DailyGraphPeriods.Rolling370Days, StringComparison.Ordinal))
        {
            q.Add("period=" + Uri.EscapeDataString(periodKey));
        }

        if (!string.IsNullOrEmpty(tag))
        {
            q.Add("tag=" + Uri.EscapeDataString(tag));
        }

        return q.Count == 0 ? string.Empty : "?" + string.Join("&", q);
    }

    private void SetCache(string key, object? value, DateTime expiresAtUtc)
    {
        _cache[key] = (value, expiresAtUtc);
        if (_cache.Count <= MaxCacheEntries)
        {
            return;
        }

        // Tag filters and period combinations produce unbounded keys. Remove expired
        // entries first. If the cache is still over the cap, remove arbitrary
        // entries. Persistent stats storage still holds the dropped values.
        var now = DateTime.UtcNow;
        foreach (var expired in _cache
                     .Where(entry => entry.Value.ExpiresAtUtc > DateTime.MinValue && entry.Value.ExpiresAtUtc <= now)
                     .Select(entry => entry.Key)
                     .ToList())
        {
            _cache.TryRemove(expired, out _);
        }

        var overflow = _cache.Count - MaxCacheEntries;
        if (overflow <= 0)
        {
            return;
        }

        foreach (var keyToRemove in _cache.Keys.Take(overflow))
        {
            _cache.TryRemove(keyToRemove, out _);
        }
    }

    private async Task<T> GetJsonCachedOrThrowAsync<T>(string requestUri, TimeSpan ttl, JsonTypeInfo<T> jsonTypeInfo, CancellationToken cancellationToken) where T : class
    {
        var now = DateTime.UtcNow;
        if (_cache.TryGetValue(requestUri, out var entry) && entry.ExpiresAtUtc > now && entry.Value is T cachedValue)
        {
            return cachedValue;
        }

        try
        {
            var result = await GetJsonOrThrowAsync(requestUri, jsonTypeInfo, cancellationToken);
            SetCache(requestUri, result, now.Add(ttl));
            return result;
        }
        catch (Exception ex) when (IsOfflineException(ex))
        {
            // Do not fallback for auth failures
            if (ex is InvalidOperationException ioe && ioe.Message.Contains("Sign in required", StringComparison.Ordinal))
            {
                throw;
            }

            if (_cache.TryGetValue(requestUri, out var stale) && stale.Value is T staleVal)
            {
                return staleVal;
            }

            if (TryReadPersistent(requestUri, out T? persisted, jsonTypeInfo) && persisted != null)
            {
                SetCache(requestUri, persisted, now.Add(ttl));
                return persisted;
            }

            throw;
        }
    }

    private async Task<T> GetJsonOrThrowAsync<T>(string requestUri, JsonTypeInfo<T> jsonTypeInfo, CancellationToken cancellationToken) where T : class
    {
        using var res = await Client.GetAsync(requestUri, cancellationToken);
        if (res.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new InvalidOperationException("Sign in first, then try again.");
        }

        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync(jsonTypeInfo, cancellationToken);
        return body is null
            ? throw new InvalidOperationException("Empty response from the statistics API.")
            : body;
    }
}
