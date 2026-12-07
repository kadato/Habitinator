using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>
///     The saved preference decides the theme. The theme cookie is only a render
///     hint for the server, and a pinned Light or Dark choice must ignore OS changes.
/// </summary>
public sealed partial class ThemeE2ETests
{
    [GeneratedRegex("aria-checked=\"(true|false)\"")]
    private static partial Regex CheckedRegex();

    [SkippableFact]
    public async Task System_theme_is_the_default_and_a_pinned_theme_ignores_os_changes()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync(new BrowserNewPageOptions { ColorScheme = ColorScheme.Light });
        await WebE2E.SignInAsGuestAsync(page);

        await AssertThemeAsync(page, expectedLight: true);

        await page.GotoAsync(
            $"{WebE2E.BaseUrl}/settings",
            new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        var themeSwitch = page.Locator("label:has-text('Sync with system') input[role=switch]");
        await Assertions.Expect(themeSwitch).ToBeCheckedAsync(
            new LocatorAssertionsToBeCheckedOptions { Timeout = 30_000 });

        // The server renders the hint's palette, but the preference is still System.
        // The settings switch must not read the hint as a pinned theme.
        await page.Context.AddCookiesAsync(
        [
            new Cookie
            {
                Name = "habitinator_theme",
                Value = "dark",
                Domain = new Uri(WebE2E.BaseUrl).Host,
                Path = "/"
            }
        ]);
        var serverRendered = await (await page.APIRequest.GetAsync($"{WebE2E.BaseUrl}/settings")).TextAsync();
        var syncControl = serverRendered.IndexOf("Sync with system", StringComparison.Ordinal);
        syncControl.Should().BeGreaterThan(0, "the settings page must contain the theme switch");
        var switchMarkup = serverRendered[Math.Max(0, syncControl - 700)..syncControl];
        var checkedMatches = CheckedRegex().Matches(switchMarkup);
        checkedMatches.Should().NotBeEmpty("the theme switch markup must carry aria-checked");
        checkedMatches[^1].Groups[1].Value.Should().Be("true", "a System preference must not be stored as a pinned theme");

        // The hint says dark, the OS says light. The client must resolve the saved
        // System preference and settle on the light palette.
        await page.GotoAsync(
            $"{WebE2E.BaseUrl}/settings",
            new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await AssertThemeAsync(page, expectedLight: true);

        // Pin dark. An OS switch to light must not move the palette or the class.
        await themeSwitch.ClickAsync();
        await Assertions.Expect(themeSwitch).Not.ToBeCheckedAsync(
            new LocatorAssertionsToBeCheckedOptions { Timeout = 10_000 });
        await AssertThemeAsync(page, expectedLight: false);

        await page.EmulateMediaAsync(new PageEmulateMediaOptions { ColorScheme = ColorScheme.Light });
        await AssertThemeAsync(page, expectedLight: false);

        // Back to System. The page follows the OS again, both ways.
        await themeSwitch.ClickAsync();
        await Assertions.Expect(themeSwitch).ToBeCheckedAsync(
            new LocatorAssertionsToBeCheckedOptions { Timeout = 10_000 });
        await AssertThemeAsync(page, expectedLight: true);

        await page.EmulateMediaAsync(new PageEmulateMediaOptions { ColorScheme = ColorScheme.Dark });
        await AssertThemeAsync(page, expectedLight: false);
    }

    [SkippableFact]
    public async Task Theme_is_remembered_per_user_on_a_fresh_browser()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        var suffix = Guid.NewGuid().ToString("N");
        var emailA = $"theme-a-{suffix}@test.local";
        var emailB = $"theme-b-{suffix}@test.local";
        const string password = "TestUser1!Aa";

        await RegisterAndSetThemeAsync(emailA, password, AppTheme.Dark);
        await RegisterAndSetThemeAsync(emailB, password, AppTheme.Light);

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync(new BrowserNewPageOptions { ColorScheme = ColorScheme.Light });

        // A new browser has no local prefs. The server copy must win over the
        // system default instead of being replaced by it.
        await SignInAsync(page, emailA, password);
        await AssertThemeAsync(page, expectedLight: false);
        await AssertSavedThemeAsync(page, emailA, AppTheme.Dark);
        await AssertSettingsPinnedAsync(page, AppTheme.Dark);

        await ClearBrowserStateAsync(page);
        await SignInAsync(page, emailB, password);
        await AssertThemeAsync(page, expectedLight: true);
        await AssertSavedThemeAsync(page, emailB, AppTheme.Light);
        await AssertSettingsPinnedAsync(page, AppTheme.Light);

        await ClearBrowserStateAsync(page);
        await SignInAsync(page, emailA, password);
        await AssertThemeAsync(page, expectedLight: false);
        await AssertSavedThemeAsync(page, emailA, AppTheme.Dark);
        await AssertSettingsPinnedAsync(page, AppTheme.Dark);
    }

    private static async Task RegisterAndSetThemeAsync(string email, string password, AppTheme theme)
    {
        using var http = new HttpClient { BaseAddress = new Uri(WebE2E.BaseUrl) };

        using var register = await http.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest(email, password),
            JsonDefaults.Api);
        register.EnsureSuccessStatusCode();

        using var login = await http.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(email, password, RememberMe: false),
            JsonDefaults.Api);
        login.EnsureSuccessStatusCode();
        var session = await login.Content.ReadFromJsonAsync<LoginResponse>(JsonDefaults.Api)
            ?? throw new InvalidOperationException("Empty login response.");

        var preferences = UserPreferences.CreateDefault();
        preferences.Theme = theme;
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/settings/preferences")
        {
            Content = JsonContent.Create(preferences, options: JsonDefaults.Api)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        using var response = await http.SendAsync(request);
        response.EnsureSuccessStatusCode();
    }

    private static async Task SignInAsync(IPage page, string email, string password)
    {
        await page.GotoAsync(
            $"{WebE2E.BaseUrl}/auth/login",
            new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await page.GetByRole(AriaRole.Textbox, new() { Name = "Email" }).FillAsync(email);
        await page.GetByRole(AriaRole.Textbox, new() { Name = "Password" }).FillAsync(password);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
        await page.WaitForSelectorAsync(
            ".board-shell",
            new PageWaitForSelectorOptions { Timeout = 60_000 });
    }

    private static async Task ClearBrowserStateAsync(IPage page)
    {
        await page.EvaluateAsync("() => localStorage.clear()");
        await page.Context.ClearCookiesAsync();
    }

    private static async Task AssertSettingsPinnedAsync(IPage page, AppTheme expected)
    {
        await page.GotoAsync(
            $"{WebE2E.BaseUrl}/settings",
            new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });

        var switchEl = page.Locator("label:has-text('Sync with system') input[role=switch]");
        await Assertions.Expect(switchEl).Not.ToBeCheckedAsync(
            new LocatorAssertionsToBeCheckedOptions { Timeout = 30_000 });

        var nextTheme = expected == AppTheme.Dark ? "Light mode" : "Dark mode";
        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = nextTheme }))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 30_000 });
    }

    private static async Task AssertSavedThemeAsync(IPage page, string email, AppTheme expected)
    {
        var key = "user_preferences_v1_" + email;
        await page.WaitForFunctionAsync(
            """
            ([key, theme]) => {
                const raw = localStorage.getItem(key);
                if (!raw) return false;
                try {
                    return JSON.parse(raw).theme === theme;
                } catch {
                    return false;
                }
            }
            """,
            new object?[] { key, (int)expected },
            new PageWaitForFunctionOptions { Timeout = 30_000 });

        var saved = await page.EvaluateAsync<int?>(
            """
            (key) => {
                const raw = localStorage.getItem(key);
                if (!raw) return null;
                const prefs = JSON.parse(raw);
                return typeof prefs.theme === 'number' ? prefs.theme : null;
            }
            """,
            key);

        saved.Should().Be((int)expected, "the server theme must be written to this user's local copy");
    }

    private static async Task AssertThemeAsync(IPage page, bool expectedLight)
    {
        var expectedClass = expectedLight ? "light-theme" : "dark-theme";
        await Assertions.Expect(page.Locator("html")).ToHaveClassAsync(
            new Regex($"(^|\\s){expectedClass}(\\s|$)"),
            new LocatorAssertionsToHaveClassOptions { Timeout = 30_000 });

        // MudBlazor renders its palette into the page. A class-only assertion would
        // miss the half-switched state where the palette follows the OS instead.
        var backgroundIsLight = await page.EvaluateAsync<bool>(
            """
            () => {
                const value = getComputedStyle(document.body).backgroundColor;
                const channels = (value.match(/[\d.]+/g) || []).map(Number);
                const luminance = (0.2126 * channels[0] + 0.7152 * channels[1] + 0.0722 * channels[2]) / 255;
                return luminance > 0.5;
            }
            """);

        backgroundIsLight.Should().Be(
            expectedLight,
            "the class and the MudBlazor palette must resolve to the same theme");
    }
}
