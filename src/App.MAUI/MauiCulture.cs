using App.Shared.RCL.Localization;

namespace App.MAUI;

/// <summary>
///     Applies the language picked in Settings. Without a saved choice the app keeps the device
///     language, as it did before the picker existed.
/// </summary>
public static class MauiCulture
{
    /// <summary>Device-local preference. The web keeps its choice in the culture cookie instead.</summary>
    public const string PreferenceKey = "ui-language";

    public static void ApplySavedLanguage()
    {
        var saved = Microsoft.Maui.Storage.Preferences.Get(PreferenceKey, string.Empty);
        if (!string.IsNullOrWhiteSpace(saved))
        {
            AppCulture.Apply(saved, forProcess: true);
        }
    }

    public static void Save(string language)
    {
        var resolved = AppCulture.Resolve(language);
        Microsoft.Maui.Storage.Preferences.Set(PreferenceKey, resolved);
        AppCulture.Apply(resolved, forProcess: true);
    }
}
