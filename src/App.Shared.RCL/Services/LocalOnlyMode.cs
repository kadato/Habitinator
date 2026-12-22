namespace App.Shared.RCL.Services;

/// <summary>
///     Constants and helpers for local-only mode, where the client stores all data
///     on this device without an account or any server requests.
/// </summary>
public static class LocalOnlyMode
{
    public const string Email = "local@habitinator.local";
    public const string UserKey = "LOCAL@HABITINATOR.LOCAL";
    public const string ClaimType = "habitinator_local_only";
    public const string SettingsKey = "habitinator.auth.local_only.v1";

    public static bool IsLocalOnlyEmail(string? email) =>
        string.Equals(email?.Trim(), Email, StringComparison.OrdinalIgnoreCase);
}
