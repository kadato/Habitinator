namespace App.Shared.RCL.Models;

/// <summary>Access scopes for MCP personal tokens.</summary>
public static class McpTokenScopes
{
    public const string Full = "full";
    public const string ReadOnly = "read_only";
    public const string TrackingOnly = "tracking_only";

    public static readonly string[] All = [Full, TrackingOnly, ReadOnly];

    public static string Normalize(string? scope)
    {
        if (string.IsNullOrWhiteSpace(scope))
        {
            return Full;
        }

        var parts = scope.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            switch (part.Trim().ToLowerInvariant())
            {
                case "readonly":
                case "read_only":
                case "read":
                    return ReadOnly;
                case "trackingonly":
                case "tracking_only":
                case "tracking":
                    return TrackingOnly;
                case "full":
                    return Full;
            }
        }

        return Full;
    }

    public static string DisplayName(string? scope) => Normalize(scope) switch
    {
        ReadOnly => Loc.Common["Read only"],
        TrackingOnly => Loc.Common["Tracking only"],
        _ => Loc.Common["Full access"],
    };
}
