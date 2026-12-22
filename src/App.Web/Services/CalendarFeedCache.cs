using App.Shared.RCL.Models;

using Microsoft.Extensions.Caching.Memory;

namespace App.Web.Services;

public sealed record CachedCalendarFeed(
    Guid UserId,
    string CalendarIcs,
    DateOnly LocalToday,
    string? TimeZoneOverrideId = null,
    TimeSpan? DayStartLocalTime = null);

/// <summary>
///     In-memory cache for rendered read-only .ics calendar feeds. External calendar apps
///     polling every 15 to 60 minutes hit this cache instead of waking Neon when neither the
///     board nor the local day changed.
/// </summary>
public sealed class CalendarFeedCache(IMemoryCache cache)
{
    private const string KeyPrefix = "calendar_feed:";
    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(1);

    private readonly Lock _indexGate = new();
    private readonly Dictionary<Guid, HashSet<string>> _userTokens = [];

    public void Set(string tokenHash, CachedCalendarFeed entry)
    {
        var cacheKey = KeyPrefix + tokenHash;
        cache.Set(cacheKey, entry, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = CacheTtl
        });

        lock (_indexGate)
        {
            if (!_userTokens.TryGetValue(entry.UserId, out var hashes))
            {
                hashes = new HashSet<string>(StringComparer.Ordinal);
                _userTokens[entry.UserId] = hashes;
            }

            hashes.Add(tokenHash);
        }
    }

    public bool TryGet(string tokenHash, DateOnly expectedToday, out CachedCalendarFeed? entry)
    {
        if (cache.TryGetValue(KeyPrefix + tokenHash, out CachedCalendarFeed? found)
            && found is not null
            && found.LocalToday == expectedToday)
        {
            entry = found;
            return true;
        }

        entry = null;
        return false;
    }

    public bool TryGetCurrent(string tokenHash, out CachedCalendarFeed? entry)
    {
        if (cache.TryGetValue(KeyPrefix + tokenHash, out CachedCalendarFeed? found)
            && found is not null)
        {
            var tz = new ServerTimeZoneService();
            tz.SetOverride(found.TimeZoneOverrideId);
            var currentToday = DailySchedule.LocalToday(tz, found.DayStartLocalTime);
            if (currentToday == found.LocalToday)
            {
                entry = found;
                return true;
            }
        }

        entry = null;
        return false;
    }

    public void InvalidateUser(Guid userId)
    {
        string[] hashes;
        lock (_indexGate)
        {
            if (!_userTokens.Remove(userId, out var set) || set.Count == 0)
            {
                return;
            }

            hashes = [.. set];
        }

        foreach (var hash in hashes)
        {
            cache.Remove(KeyPrefix + hash);
        }
    }
}
