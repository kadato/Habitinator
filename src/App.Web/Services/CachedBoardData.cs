using App.Shared.RCL.Models;

namespace App.Web.Services;

/// <summary>Board snapshot plus the local day and day-context it was built for, so a warm cache hit needs no DB query.</summary>
public sealed record CachedBoardSnapshot(
    BoardSnapshot Snapshot,
    DateOnly Today,
    TimeSpan? DayStartLocalTime = null,
    string? TimeZoneOverrideId = null);

/// <summary>Daily streak map plus the local day and day-context it was calculated for.</summary>
public sealed record CachedStreakMap(
    Dictionary<Guid, int> Streaks,
    DateOnly Today,
    TimeSpan? DayStartLocalTime = null,
    string? TimeZoneOverrideId = null);
