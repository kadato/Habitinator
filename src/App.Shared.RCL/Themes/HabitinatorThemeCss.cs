using MudBlazor;

namespace App.Shared.RCL.Themes;

/// <summary>
///     Pre-builds scoped light and dark MudBlazor CSS variable blocks so the SSR shell can
///     switch between palettes via <c>html.light-theme</c> and <c>html.dark-theme</c> on first
///     paint without triggering a full-page reload.
/// </summary>
public static class HabitinatorThemeCss
{
    public static string BothScopedStyleElements { get; } = BuildBothScopedStyleElements();

    private static string BuildBothScopedStyleElements()
    {
        var light = BuildScopedCss(isDark: false, "html.light-theme");
        var dark = BuildScopedCss(isDark: true, "html.dark-theme");
        return $"{light}\n{dark}";
    }

    internal static string BuildScopedCss(bool isDark, string scopeSelector)
    {
        var provider = new ThemeAccessor(HabitinatorMudTheme.Default, isDark);
        var raw = provider.RenderCss();
        return raw.Replace(":root {", $"{scopeSelector} {{", StringComparison.Ordinal)
                  .Replace(":root{", $"{scopeSelector}{{", StringComparison.Ordinal);
    }

    private sealed class ThemeAccessor : MudThemeProvider
    {
        public ThemeAccessor(MudTheme theme, bool isDark)
        {
            Theme = theme;
            IsDarkMode = isDark;
        }

        public string RenderCss() => BuildTheme();
    }
}
