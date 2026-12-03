using System.Globalization;
using System.Resources;

using App.Shared.RCL.Localization;

using FluentAssertions;

namespace App.Shared.RCL.Tests;

public sealed class LocalizationTests
{
    private static readonly string[] Tables =
        ["Common", "Auth", "Board", "Dialogs", "Settings", "Ai", "Stats", "System"];

    [Fact]
    public void Every_Table_Is_Embedded_In_The_Assembly()
    {
        var resources = typeof(Loc).Assembly.GetManifestResourceNames();

        foreach (var table in Tables)
        {
            resources.Should().Contain(
                $"App.Shared.RCL.Localization.{table}.resources",
                "because {0} strings must ship with the UI assembly",
                table);
        }
    }

    [Fact]
    public void Every_Table_Holds_At_Least_One_Entry()
    {
        foreach (var table in Tables)
        {
            var manager = new ResourceManager($"App.Shared.RCL.Localization.{table}", typeof(Loc).Assembly);
            var set = manager.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false);

            set.Should().NotBeNull();
            set.Cast<System.Collections.DictionaryEntry>().Should().NotBeEmpty();
        }
    }

    [Fact]
    public void Resolve_Maps_Culture_Names_To_A_Supported_Language()
    {
        AppCulture.Resolve("hu-HU").Should().Be("hu");
        AppCulture.Resolve("HU").Should().Be("hu");
        AppCulture.Resolve("en-US").Should().Be("en");
        AppCulture.Resolve("de-DE").Should().Be("en");
        AppCulture.Resolve(null).Should().Be("en");
        AppCulture.Resolve(" ").Should().Be("en");
    }

    [Fact]
    public void Display_Names_Cover_Every_Supported_Language()
    {
        foreach (var language in AppCulture.SupportedLanguages)
        {
            AppCulture.DisplayNames.Should().ContainKey(language);
            AppCulture.DisplayNames[language].Should().NotBeNullOrWhiteSpace();
        }
    }

    [Fact]
    public void Every_Table_Ships_A_Satellite_For_Every_Supported_Language()
    {
        foreach (var language in AppCulture.SupportedLanguages.Where(l => l != AppCulture.DefaultLanguage))
        {
            var culture = CultureInfo.GetCultureInfo(language);

            foreach (var table in Tables)
            {
                var manager = new ResourceManager($"App.Shared.RCL.Localization.{table}", typeof(Loc).Assembly);
                var neutral = manager.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false)
                              ?? throw new InvalidOperationException($"No neutral resource set for {table}.");
                var translated = manager.GetResourceSet(culture, createIfNotExists: true, tryParents: false)
                                 ?? throw new InvalidOperationException($"{table} must ship a {language} satellite.");

                var neutralKeys = neutral.Cast<System.Collections.DictionaryEntry>().Select(e => e.Key).ToHashSet();
                var translatedKeys = translated.Cast<System.Collections.DictionaryEntry>().Select(e => e.Key).ToHashSet();
                translatedKeys.Should().BeEquivalentTo(
                    neutralKeys, "because {0} must translate every key for {1}", table, language);
            }
        }
    }

    [Fact]
    public void Hungarian_Text_Is_Used_For_The_Current_UI_Culture()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("hu");
            Loc.Common["Sign in"].Should().Be("Bejelentkezés");
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void Unknown_Key_Falls_Back_To_The_Key()
    {
        Loc.Common["Not a real key"].Should().Be("Not a real key");
    }

    [Fact]
    public void Format_Overload_Fills_Placeholders_With_The_Current_Culture()
    {
        Loc.System["Item {0} has no title.", 7].Should().Be("Item 7 has no title.");
    }
}
