namespace App.Shared.RCL.Services;

/// <summary>
///     The routes the clients treat specially. Auth pages stay out of the in-app back stack
///     because a session change clears it, and the board root is the exit point for a back press.
/// </summary>
public static class AppRoutes
{
    private static readonly string[] s_authPaths =
    [
        "/auth/login",
        "/auth/register",
        "/auth/forgot-password",
        "/auth/reset-password",
        "/login",
        "/register"
    ];

    /// <summary>True for the sign-in, register, and password pages, with or without a trailing slash.</summary>
    public static bool IsAuth(string? path) =>
        s_authPaths.Contains(Normalize(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>True for the board root, which is the empty path after trimming slashes.</summary>
    public static bool IsHome(string? path) => Normalize(path).Length == 0;

    private static string Normalize(string? path) => (path ?? string.Empty).TrimEnd('/');
}
