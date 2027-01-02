using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace App.Shared.RCL.Services.Remote;

public sealed class RemoteActivityStatisticsReader : IActivityStatisticsReader, IDisposable
{
    private const string StatsOverviewCacheKeyPrefix = "habitinator_stats_overview_cache_v2";
    private const int MaxCacheEntries = 120;
    private const string StatsPersistentPrefix = "habitinator_stats_v3_";
    private const string StatsIndexKey = "habitinator_stats_index_v3";
    private const string OverviewEndpoint = "api/activity/overview";
    private const string CursorEndpoint = "api/activity/cursor";
    private readonly IHttpClientFactory _http;
    private readonly ILocalSettingsStore? _localStore;
    private readonly IServiceProvider? _services;
    private readonly ILogger<RemoteActivityStatisticsReader>? _logger;
    private readonly ConcurrentDictionary<string, (object? Value, DateTime ExpiresAtUtc)> _cache = new();
    private readonly SemaphoreSlim _reconcileGate = new(1, 1);
    private string? _persistedOverviewKey;
    private string? _lastCursor;
    private string? _cursorUserKey;
    private static readonly TimeSpan DefaultCacheTtl = TimeSpan.FromSeconds(60);

    public RemoteActivityStatisticsReader(
        IHttpClientFactory http,
        ILocalSettingsStore? localStore = null,
        ILogger<RemoteActivityStatisticsReader>? logger = null,
        IServiceProvider? services = null)
    {
        _http = http;
        _localStore = localStore;
        _logger = logger;
        _services = services;
    }

    private HttpClient Client => _http.CreateClient("api");

    // Resolved lazily. The MAUI session provider reaches back to the board store, and
    // the board store sits behind this reader through RemoteBoardDataService.
    private IClientSessionProvider? Session => TryGetSession(out var session) ? session : null;

    private string? ActiveUserKey => Session?.Email;

    private bool SessionKeyReady
    {
        get
        {
            if (!TryGetSession(out var session))
            {
                return false;
            }

            return session is null || !string.IsNullOrWhiteSpace(session.Email);
        }
    }

    private bool TryGetSession(out IClientSessionProvider? session)
    {
        if (_services is null)
        {
            session = null;
            return true;
        }

        try
        {
            session = _services.GetService<IClientSessionProvider>();
            return true;
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Could not resolve the session for stats cache keys.");
            session = null;
            return false;
        }
    }

    private string OverviewKey => ScopedKey(StatsOverviewCacheKeyPrefix, ActiveUserKey);

    private string IndexKey => ScopedKey(StatsIndexKey, ActiveUserKey);

    private static string ScopedKey(string prefix, string? userKey) =>
        string.IsNullOrWhiteSpace(userKey)
            ? prefix
            : $"{prefix}_{userKey.Trim().ToUpperInvariant()}";

    /// <summary>
    ///     Loads the persisted overview for the current user once. The synchronous cache reads
    ///     run before the first network call, so the first paint has data without waiting.
    /// </summary>
    private void EnsurePersistedOverview()
    {
        if (_localStore is null || !SessionKeyReady)
        {
            return;
        }

        var key = OverviewKey;
        if (string.Equals(_persistedOverviewKey, key, StringComparison.Ordinal))
        {
            return;
        }

        _persistedOverviewKey = key;
        _cache.Clear();

        // A user-scoped key has no claim to the pre-scoping cache. Discard it
        // rather than showing one account's overview to the next account.
        if (ActiveUserKey is not null)
        {
            ClearLegacyPersistentEntries();
        }

        string? raw = null;
        try
        {
            raw = _localStore.Read(key);
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Persisted stats overview read failed; ignoring it.");
        }

        if (string.IsNullOrEmpty(raw))
        {
            return;
        }

        try
        {
            var cached = SharedJson.Deserialize<ActivityOverviewDto>(raw);
            if (cached is null)
            {
                return;
            }

            // Serve the persisted copy for a fast first paint and offline fallback,
            // but mark it expired so an online load always refreshes it.
            SetCache(OverviewEndpoint, cached, DateTime.MinValue);
            SetCache($"{OverviewEndpoint}?period={DailyGraphPeriods.Rolling370Days}", cached, DateTime.MinValue);
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Persisted stats overview is corrupted; ignoring it.");
        }
    }

    public async Task<ActivityOverviewDto> GetOverviewAsync(string? periodKey, string? tag = null,
        CancellationToken cancellationToken = default)
    {
        EnsurePersistedOverview();
        var path = OverviewEndpoint + BuildActivityQuery(periodKey, tag);
        var (result, fromNetwork) = await GetJsonCachedOrThrowAsync(path, DefaultCacheTtl, SharedJson.Info<ActivityOverviewDto>(), cancellationToken);
        if (fromNetwork)
        {
            var isDefaultOverview =
                (string.IsNullOrEmpty(periodKey) || string.Equals(periodKey, DailyGraphPeriods.Rolling370Days, StringComparison.Ordinal))
                && string.IsNullOrEmpty(tag);
            if (isDefaultOverview && _localStore != null && SessionKeyReady)
            {
                try
                {
                    _localStore.Write(OverviewKey, SharedJson.Serialize(result));
                }
                catch (Exception ex)
                {
                    _logger?.LogDebug(ex, "Stats overview cache write failed; continuing without persisting.");
                }
            }
            else
            {
                WritePersistent(path, result, SharedJson.Info<ActivityOverviewDto>());
            }
        }

        return result;
    }

    public Task<ActivityDashboardDto> GetDashboardAsync(string? periodKey, string? tag = null,
        CancellationToken cancellationToken = default)
    {
        var path = "api/activity/dashboard" + BuildActivityQuery(periodKey, tag);
        return GetJsonWithPersistentCacheAsync(path, SharedJson.Info<ActivityDashboardDto>(), cancellationToken);
    }

    public Task<DailyContributionsViewDto> GetDailyContributionsAsync(string? periodKey, string? tag = null,
        CancellationToken cancellationToken = default)
    {
        var path = "api/activity/daily-contributions" + BuildActivityQuery(periodKey, tag);
        return GetJsonWithPersistentCacheAsync(path, SharedJson.Info<DailyContributionsViewDto>(), cancellationToken);
    }

    public Task<HabitContributionsViewDto> GetHabitContributionsAsync(string? periodKey, string? tag = null,
        CancellationToken cancellationToken = default)
    {
        var path = "api/activity/habit-contributions" + BuildActivityQuery(periodKey, tag);
        return GetJsonWithPersistentCacheAsync(path, SharedJson.Info<HabitContributionsViewDto>(), cancellationToken);
    }

    public Task<ActivityDayDetailDto> GetActivityDayDetailAsync(DateOnly day, string? tag = null,
        CancellationToken cancellationToken = default)
    {
        var s = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var path = "api/activity/day?date=" + Uri.EscapeDataString(s) +
                   (string.IsNullOrEmpty(tag) ? string.Empty : "&tag=" + Uri.EscapeDataString(tag));
        return GetJsonWithPersistentCacheAsync(path, SharedJson.Info<ActivityDayDetailDto>(), cancellationToken);
    }

    private async Task<T> GetJsonWithPersistentCacheAsync<T>(
        string path,
        JsonTypeInfo<T> jsonTypeInfo,
        CancellationToken cancellationToken)
        where T : class
    {
        var (result, fromNetwork) = await GetJsonCachedOrThrowAsync(path, DefaultCacheTtl, jsonTypeInfo, cancellationToken);
        if (fromNetwork)
        {
            WritePersistent(path, result, jsonTypeInfo);
        }

        return result;
    }

    public void InvalidateCache()
    {
        _cache.Clear();
        ClearPersistentStore();
    }

    public void MarkStale()
    {
        foreach (var key in _cache.Keys.ToList())
        {
            if (_cache.TryGetValue(key, out var entry))
            {
                _cache.TryUpdate(key, (entry.Value, DateTime.MinValue), entry);
            }
        }
    }

    public void ApplyOptimisticActivity(
        Models.ActivityEventType eventType,
        Guid? boardItemId,
        DateOnly localDay,
        int? durationSeconds = null)
    {
        EnsurePersistedOverview();
        var delta = eventType switch
        {
            Models.ActivityEventType.HabitPlus
                or Models.ActivityEventType.DailyComplete
                or Models.ActivityEventType.TodoComplete
                or Models.ActivityEventType.TimerSession => 1,
            Models.ActivityEventType.DailyUncomplete
                or Models.ActivityEventType.TodoUncomplete => -1,
            _ => 0
        };
        var focusDeltaMinutes = eventType == Models.ActivityEventType.TimerSession && durationSeconds is > 0
            ? (durationSeconds.Value + 30) / 60
            : 0;

        if (delta == 0 && focusDeltaMinutes == 0)
        {
            return;
        }

        foreach (var key in _cache.Keys.ToList())
        {
            if (!_cache.TryGetValue(key, out var entry) || entry.Value is not ActivityOverviewDto overview)
            {
                continue;
            }

            if (localDay < overview.Dashboard.RangeStart || localDay > overview.Dashboard.RangeEnd)
            {
                continue;
            }

            var patched = PatchOverview(overview, eventType, boardItemId, localDay, delta, focusDeltaMinutes);
            _cache.TryUpdate(key, (patched, DateTime.MinValue), entry);
        }
    }

    private static ActivityOverviewDto PatchOverview(
        ActivityOverviewDto overview,
        Models.ActivityEventType eventType,
        Guid? boardItemId,
        DateOnly localDay,
        int delta,
        int focusDeltaMinutes)
    {
        var dashboard = PatchDashboard(overview.Dashboard, localDay, delta, focusDeltaMinutes);
        var dailies = boardItemId is { } dailyId && eventType is Models.ActivityEventType.DailyComplete or Models.ActivityEventType.DailyUncomplete or Models.ActivityEventType.TimerSession
            ? PatchDailyContributions(overview.DailyContributions, dailyId, localDay, eventType, delta, focusDeltaMinutes)
            : overview.DailyContributions;
        var habits = boardItemId is { } habitId && eventType is Models.ActivityEventType.HabitPlus or Models.ActivityEventType.TimerSession
            ? PatchHabitContributions(overview.HabitContributions, habitId, localDay, eventType, delta, focusDeltaMinutes)
            : overview.HabitContributions;
        return new ActivityOverviewDto(dashboard, dailies, habits);
    }

    private static ActivityDashboardDto PatchDashboard(
        ActivityDashboardDto dashboard,
        DateOnly localDay,
        int delta,
        int focusDeltaMinutes)
    {
        var maxDayCount = dashboard.MaxDayCount;
        var busiestDay = dashboard.BusiestDay;
        List<ActivityHeatmapCellDto>? newHeatmap = null;
        for (var i = 0; i < dashboard.Heatmap.Count; i++)
        {
            var cell = dashboard.Heatmap[i];
            if (!cell.InDataRange || cell.Date != localDay)
            {
                continue;
            }

            var nextCount = Math.Max(0, cell.Count + delta);
            if (nextCount > maxDayCount)
            {
                maxDayCount = nextCount;
                busiestDay = localDay;
            }
            else if (nextCount == maxDayCount && maxDayCount > 0 && (busiestDay is null || localDay > busiestDay.Value))
            {
                busiestDay = localDay;
            }

            var nextIntensity = ScaleIntensity(nextCount, maxDayCount);
            newHeatmap = [.. dashboard.Heatmap];
            newHeatmap[i] = cell with { Count = nextCount, Intensity = nextIntensity };
            break;
        }

        List<ActivityWeekBarDto>? newWeekBars = null;
        for (var i = 0; i < dashboard.WeekBars.Count; i++)
        {
            var bar = dashboard.WeekBars[i];
            if (localDay < bar.WeekStart || localDay > bar.WeekStart.AddDays(6))
            {
                continue;
            }

            newWeekBars = [.. dashboard.WeekBars];
            newWeekBars[i] = bar with
            {
                EventCount = Math.Max(0, bar.EventCount + delta),
                FocusMinutes = Math.Max(0, bar.FocusMinutes + focusDeltaMinutes)
            };
            break;
        }

        return dashboard with
        {
            Heatmap = newHeatmap ?? dashboard.Heatmap,
            WeekBars = newWeekBars ?? dashboard.WeekBars,
            TotalEvents = Math.Max(0, dashboard.TotalEvents + delta),
            TotalFocusMinutes = Math.Max(0, dashboard.TotalFocusMinutes + focusDeltaMinutes),
            MaxDayCount = maxDayCount,
            BusiestDay = busiestDay
        };
    }

    private static DailyContributionsViewDto PatchDailyContributions(
        DailyContributionsViewDto view,
        Guid itemId,
        DateOnly localDay,
        Models.ActivityEventType eventType,
        int delta,
        int focusDeltaMinutes)
    {
        var g = FindGraphIndex(view.Graphs, itemId, static x => x.BoardItemId);
        if (g < 0)
        {
            return view;
        }

        var graph = view.Graphs[g];
        var updatedGraph = graph;
        if (eventType is Models.ActivityEventType.DailyComplete or Models.ActivityEventType.DailyUncomplete)
        {
            updatedGraph = PatchDailyHeatmapCell(updatedGraph, localDay, delta);
        }

        if (focusDeltaMinutes > 0)
        {
            updatedGraph = updatedGraph with { FocusMinutes = updatedGraph.FocusMinutes + focusDeltaMinutes };
        }

        var newGraphs = new List<DailyContributionGraphDto>(view.Graphs) { [g] = updatedGraph };
        return view with { Graphs = newGraphs };
    }

    private static int FindGraphIndex<T>(IReadOnlyList<T> graphs, Guid itemId, Func<T, Guid> getId)
    {
        for (var i = 0; i < graphs.Count; i++)
        {
            if (getId(graphs[i]) == itemId)
            {
                return i;
            }
        }

        return -1;
    }

    private static DailyContributionGraphDto PatchDailyHeatmapCell(
        DailyContributionGraphDto graph,
        DateOnly localDay,
        int delta)
    {
        for (var i = 0; i < graph.Heatmap.Count; i++)
        {
            var cell = graph.Heatmap[i];
            if (!cell.InDataRange || cell.Date != localDay)
            {
                continue;
            }

            var nextCount = delta > 0 ? Math.Max(1, cell.Count + 1) : 0;
            var nextIntensity = nextCount > 0 ? 4 : 0;
            var newHeatmap = new List<ActivityHeatmapCellDto>(graph.Heatmap)
            {
                [i] = cell with { Count = nextCount, Intensity = nextIntensity }
            };
            var nextStreak = graph.CurrentStreak;
            if (delta > 0 && cell.Count == 0)
            {
                nextStreak = graph.CurrentStreak + 1;
            }
            else if (delta < 0 && cell.Count > 0)
            {
                nextStreak = Math.Max(0, graph.CurrentStreak - 1);
            }

            return graph with
            {
                Heatmap = newHeatmap,
                MaxDayCountInRange = Math.Max(graph.MaxDayCountInRange, nextCount),
                CurrentStreak = nextStreak,
                LongestStreak = Math.Max(graph.LongestStreak, nextStreak)
            };
        }

        return graph;
    }

    private static HabitContributionsViewDto PatchHabitContributions(
        HabitContributionsViewDto view,
        Guid itemId,
        DateOnly localDay,
        Models.ActivityEventType eventType,
        int delta,
        int focusDeltaMinutes)
    {
        var g = FindGraphIndex(view.Graphs, itemId, static x => x.BoardItemId);
        if (g < 0)
        {
            return view;
        }

        var graph = view.Graphs[g];
        var updatedGraph = graph;
        if (eventType == Models.ActivityEventType.HabitPlus && delta > 0)
        {
            updatedGraph = PatchHabitHeatmapCell(updatedGraph, localDay);
        }

        if (focusDeltaMinutes > 0)
        {
            updatedGraph = updatedGraph with { FocusMinutes = updatedGraph.FocusMinutes + focusDeltaMinutes };
        }

        var newGraphs = new List<HabitContributionGraphDto>(view.Graphs) { [g] = updatedGraph };
        return view with { Graphs = newGraphs };
    }

    private static HabitContributionGraphDto PatchHabitHeatmapCell(
        HabitContributionGraphDto graph,
        DateOnly localDay)
    {
        for (var i = 0; i < graph.Heatmap.Count; i++)
        {
            var cell = graph.Heatmap[i];
            if (!cell.InDataRange || cell.Date != localDay)
            {
                continue;
            }

            var nextCount = cell.Count + 1;
            var nextMax = Math.Max(graph.MaxDayCountInRange, nextCount);
            var nextIntensity = ScaleIntensity(nextCount, nextMax);
            var newHeatmap = new List<ActivityHeatmapCellDto>(graph.Heatmap)
            {
                [i] = cell with { Count = nextCount, Intensity = nextIntensity }
            };
            return graph with
            {
                Heatmap = newHeatmap,
                MaxDayCountInRange = nextMax,
                ActiveDayCount = cell.Count == 0 ? graph.ActiveDayCount + 1 : graph.ActiveDayCount
            };
        }

        return graph;
    }

    private static int ScaleIntensity(int count, int maxInRange) =>
        count > 0 && maxInRange > 0
            ? count switch
            {
                1 => 1,
                <= 3 => 2,
                <= 5 => 3,
                _ => 4
            }
            : 0;

    public async Task ReconcileAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _reconcileGate.WaitAsync(cancellationToken);
            try
            {
                var cursor = await GetJsonOrThrowAsync(
                    CursorEndpoint,
                    SharedJson.Info<ActivityStatsCursorDto>(),
                    cancellationToken);
                var userKey = ActiveUserKey;
                if (!string.Equals(_cursorUserKey, userKey, StringComparison.Ordinal))
                {
                    _cursorUserKey = userKey;
                    _lastCursor = null;
                }

                if (string.Equals(_lastCursor, cursor.Cursor, StringComparison.Ordinal))
                {
                    return;
                }

                _lastCursor = cursor.Cursor;
                MarkStale();
            }
            finally
            {
                _reconcileGate.Release();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Reconcile is a best-effort optimization. A failed probe leaves the
            // cache untouched and the next statistics read still refreshes it.
            _logger?.LogDebug(ex, "Activity cursor reconcile failed; keeping the statistics cache.");
        }
    }

    private void ClearPersistentStore()
    {
        if (_localStore == null || !SessionKeyReady)
        {
            return;
        }

        ClearPersistentEntries(OverviewKey, IndexKey, "Stats index reset write failed; continuing without persisting.");

        // The pre-scoping entries belong to no account and must not survive a wipe.
        ClearLegacyPersistentEntries();
    }

    /// <summary>Removes the global cache written before keys carried a user.</summary>
    private void ClearLegacyPersistentEntries()
    {
        if (_localStore == null)
        {
            return;
        }

        ClearPersistentEntries(StatsOverviewCacheKeyPrefix, StatsIndexKey, "Legacy stats cache reset failed; continuing without persisting.");
    }

    private void ClearPersistentEntries(string overviewKey, string indexKey, string logMessage)
    {
        try
        {
            _localStore!.Write(overviewKey, "");
            var indexRaw = _localStore.Read(indexKey);
            if (!string.IsNullOrEmpty(indexRaw))
            {
                var keys = SharedJson.Deserialize<HashSet<string>>(indexRaw);
                if (keys != null)
                {
                    foreach (var k in keys)
                    {
                        SafeWriteStore(k, "");
                    }
                }
            }

            _localStore.Write(indexKey, "");
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "{Message}", logMessage);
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

        // Expire only entries whose tag filter intersects with the changed item tags,
        // or entries with a null tag, which match all items. Keeping the stale snapshot
        // lets Statistics paint instantly before background revalidation.
        foreach (var key in _cache.Keys.ToList())
        {
            var cachedTag = ExtractTagFromRequestUri(key);
            if (ShouldInvalidateForTag(cachedTag, tagSet, hasTags)
                && _cache.TryGetValue(key, out var entry))
            {
                _cache.TryUpdate(key, (entry.Value, DateTime.MinValue), entry);
            }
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


    internal int CacheEntryCount => _cache.Count;

    public bool TryGetCachedOverview(string? periodKey, string? tag, out ActivityOverviewDto? overview)
    {
        EnsurePersistedOverview();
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

        overview = null;
        return false;
    }

    public bool TryGetCachedDashboard(string? periodKey, string? tag, out ActivityDashboardDto? dashboard)
    {
        var path = "api/activity/dashboard" + BuildActivityQuery(periodKey, tag);
        return TryGetCachedValue(
            path,
            SharedJson.Info<ActivityDashboardDto>(),
            () => TryGetCachedOverview(periodKey, tag, out var overview) ? overview?.Dashboard : null,
            out dashboard);
    }

    public bool TryGetCachedDailyContributions(string? periodKey, string? tag, out DailyContributionsViewDto? view)
    {
        var path = "api/activity/daily-contributions" + BuildActivityQuery(periodKey, tag);
        return TryGetCachedValue(
            path,
            SharedJson.Info<DailyContributionsViewDto>(),
            () => TryGetCachedOverview(periodKey, tag, out var overview) ? overview?.DailyContributions : null,
            out view);
    }

    public bool TryGetCachedHabitContributions(string? periodKey, string? tag, out HabitContributionsViewDto? view)
    {
        var path = "api/activity/habit-contributions" + BuildActivityQuery(periodKey, tag);
        return TryGetCachedValue(
            path,
            SharedJson.Info<HabitContributionsViewDto>(),
            () => TryGetCachedOverview(periodKey, tag, out var overview) ? overview?.HabitContributions : null,
            out view);
    }

    private bool TryGetCachedValue<T>(
        string path,
        JsonTypeInfo<T> jsonTypeInfo,
        Func<T?> fromOverview,
        out T? value)
        where T : class
    {
        if (_cache.TryGetValue(path, out var entry) && entry.Value is T cached)
        {
            value = cached;
            return true;
        }

        if (TryReadPersistent(path, out T? persisted, jsonTypeInfo) && persisted != null)
        {
            value = persisted;
            SetCache(path, persisted, DateTime.MinValue);
            return true;
        }

        // A cached overview already holds these slices.
        var overviewValue = fromOverview();
        if (overviewValue is not null)
        {
            value = overviewValue;
            SetCache(path, overviewValue, DateTime.MinValue);
            return true;
        }

        value = null;
        return false;
    }

    private string PersistentKey(string requestUri)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(requestUri));
        var prefix = string.IsNullOrWhiteSpace(ActiveUserKey)
            ? StatsPersistentPrefix
            : $"{StatsPersistentPrefix}{ActiveUserKey.Trim().ToUpperInvariant()}_";
        return $"{prefix}{Convert.ToHexString(hash)[..16]}";
    }

    private void WritePersistent<T>(string requestUri, T value, JsonTypeInfo<T> jsonTypeInfo) where T : class
    {
        if (_localStore == null || !SessionKeyReady)
        {
            return;
        }

        try
        {
            var key = PersistentKey(requestUri);
            var json = JsonSerializer.Serialize(value, jsonTypeInfo);
            _localStore.Write(key, json);
            var indexKey = IndexKey;
            var indexRaw = _localStore.Read(indexKey);
            var index = string.IsNullOrEmpty(indexRaw)
                ? []
                : SharedJson.Deserialize<HashSet<string>>(indexRaw) ?? [];
            if (index.Add(key))
            {
                _localStore.Write(indexKey, SharedJson.Serialize(index));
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
        if (_localStore == null || !SessionKeyReady)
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

    private static bool IsOfflineException(Exception ex, CancellationToken cancellationToken)
    {
        if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        if (ex is HttpRequestException or OperationCanceledException)
        {
            return true;
        }

        // Treat any InvalidOperationException that is not auth-related as offline.
        return ex is InvalidOperationException and not SignInRequiredException;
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

    private async Task<(T Value, bool FromNetwork)> GetJsonCachedOrThrowAsync<T>(string requestUri, TimeSpan ttl, JsonTypeInfo<T> jsonTypeInfo, CancellationToken cancellationToken) where T : class
    {
        var now = DateTime.UtcNow;
        if (_cache.TryGetValue(requestUri, out var entry) && entry.ExpiresAtUtc > now && entry.Value is T cachedValue)
        {
            return (cachedValue, false);
        }

        try
        {
            var result = await GetJsonOrThrowAsync(requestUri, jsonTypeInfo, cancellationToken);
            SetCache(requestUri, result, now.Add(ttl));
            return (result, true);
        }
        catch (Exception ex) when (IsOfflineException(ex, cancellationToken))
        {
            if (_cache.TryGetValue(requestUri, out var stale) && stale.Value is T staleVal)
            {
                return (staleVal, false);
            }

            if (TryReadPersistent(requestUri, out T? persisted, jsonTypeInfo) && persisted != null)
            {
                SetCache(requestUri, persisted, now.Add(ttl));
                return (persisted, false);
            }

            throw;
        }
    }

    private async Task<T> GetJsonOrThrowAsync<T>(string requestUri, JsonTypeInfo<T> jsonTypeInfo, CancellationToken cancellationToken) where T : class
    {
        using var res = await Client.GetAsync(requestUri, cancellationToken);
        if (res.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new SignInRequiredException(Loc.System["Sign in first, then try again."]);
        }

        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync(jsonTypeInfo, cancellationToken);
        return body is null
            ? throw new InvalidOperationException("Empty response from the statistics API.")
            : body;
    }

    public void Dispose()
    {
        _reconcileGate.Dispose();
        GC.SuppressFinalize(this);
    }
}
