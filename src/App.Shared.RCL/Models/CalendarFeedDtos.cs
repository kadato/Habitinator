namespace App.Shared.RCL.Models;

/// <summary>Status of the user's calendar feed token, without the secret URL.</summary>
public sealed record CalendarFeedStatusDto(
    bool HasActiveToken,
    DateTimeOffset? CreatedAtUtc,
    DateTimeOffset? LastUsedAtUtc);

/// <summary>The raw feed URL, returned only when a feed token is created or rotated.</summary>
public sealed record CalendarFeedTokenDto(string Url, DateTimeOffset? CreatedAtUtc);
