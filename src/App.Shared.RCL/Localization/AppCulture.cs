using System.Globalization;

namespace App.Shared.RCL.Localization;

/// <summary>
///     The UI languages the app ships and the rules for choosing one. Culture data comes from
///     the runtime, so the web server, the browser, and MAUI all resolve a language the same way.
/// </summary>
public static class AppCulture
{
    /// <summary>Language shown when nothing else matches.</summary>
    public const string DefaultLanguage = "en";

    /// <summary>Cookie read by <c>CookieRequestCultureProvider</c> on the web host.</summary>
    public const string CookieName = ".AspNetCore.Culture";

    /// <summary>Languages with a satellite resource file. Add a language after its satellite files exist.</summary>
    public static IReadOnlyList<string> SupportedLanguages { get; } = ["en", "hu"];

    /// <summary>Language names in their own words, for the picker.</summary>
    public static IReadOnlyDictionary<string, string> DisplayNames { get; } = new Dictionary<string, string>
    {
        ["en"] = "English",
        ["hu"] = "Magyar"
    };

    /// <summary>
    ///     Maps a culture name such as <c>hu-HU</c> or <c>en-US</c> to a supported language.
    ///     Anything unknown falls back to <see cref="DefaultLanguage" />.
    /// </summary>
    public static string Resolve(string? cultureName)
    {
        if (string.IsNullOrWhiteSpace(cultureName))
        {
            return DefaultLanguage;
        }

        var name = cultureName.Trim();
        var separator = name.IndexOfAny(['-', '_']);
        var primary = (separator >= 0 ? name[..separator] : name).ToLowerInvariant();
        return SupportedLanguages.Contains(primary, StringComparer.OrdinalIgnoreCase)
            ? primary
            : DefaultLanguage;
    }

    /// <summary>The language the current thread renders with.</summary>
    public static string CurrentLanguage =>
        Resolve(CultureInfo.CurrentUICulture.Name);

    /// <summary>
    ///     Applies a language to the current thread. On a client app, pass <paramref name="forProcess" />
    ///     so threads created later inherit the choice. The web server must pass false, because its
    ///     pooled threads serve every user.
    /// </summary>
    public static void Apply(string? cultureName, bool forProcess = false)
    {
        try
        {
            var culture = CultureInfo.GetCultureInfo(Resolve(cultureName));
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            if (forProcess)
            {
                CultureInfo.DefaultThreadCurrentCulture = culture;
                CultureInfo.DefaultThreadCurrentUICulture = culture;
            }
        }
        catch (CultureNotFoundException)
        {
            // Invariant globalization. Stay with the invariant culture.
        }
    }
}
