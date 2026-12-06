namespace App.Shared.RCL.Services;

/// <summary>
///     Local storage keys for activity data. Activity is personal, so every key carries the
///     signed-in user. The legacy keys are read once and migrated to the current user.
/// </summary>
public static class ActivityLocalKeys
{
    public const string LegacyEvents = "habitinator_activity_events_v1";
    public const string LegacyPending = "habitinator_activity_pending_v1";

    public static string Events(string? userKey) => Scoped(LegacyEvents, userKey);

    public static string Pending(string? userKey) => Scoped(LegacyPending, userKey);

    private static string Scoped(string prefix, string? userKey) =>
        string.IsNullOrWhiteSpace(userKey)
            ? prefix
            : $"{prefix}_{userKey.Trim().ToUpperInvariant()}";
}
