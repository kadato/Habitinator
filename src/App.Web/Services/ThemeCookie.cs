namespace App.Web.Services;

internal static class ThemeCookie
{
    /// <summary>
    ///     Last resolved light or dark theme. The server reads it to render the matching
    ///     MudBlazor palette on the first paint. It is a render hint, not the saved
    ///     preference. The saved preference lives in user settings and can be System.
    /// </summary>
    public const string Name = "habitinator_theme";
}
