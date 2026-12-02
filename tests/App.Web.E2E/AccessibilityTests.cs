using Deque.AxeCore.Playwright;

using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>Runs axe-core in Chromium. The target app must be running. See <see cref="WebE2E" />.</summary>
public sealed class AccessibilityTests
{
    [SkippableTheory]
    [InlineData("/")]
    [InlineData("/auth/login")]
    [InlineData("/auth/register")]
    public async Task Page_has_no_serious_or_critical_axe_violations(string path)
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        // The public pages default to the dark palette. Pin the emulated system
        // preference so the client theme handoff cannot reload the page mid-scan.
        var page = await browser.NewPageAsync(new BrowserNewPageOptions { ColorScheme = ColorScheme.Dark });
        await page.GotoAsync(
            $"{WebE2E.BaseUrl}{path}",
            new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });

        var themeState = await page.EvaluateAsync<string>(
            """
            () => {
                const title = document.querySelector('.app-top-bar__title');
                const html = document.documentElement;
                const titleStyle = title ? getComputedStyle(title) : null;
                const bodyStyle = getComputedStyle(document.body);
                return JSON.stringify({
                    classes: html.className,
                    colorScheme: getComputedStyle(html).colorScheme,
                    titleColor: titleStyle?.color,
                    titleBackground: titleStyle?.backgroundColor,
                    bodyBackground: bodyStyle.backgroundColor,
                    dailyInk: getComputedStyle(html).getPropertyValue('--hab-type-daily-ink'),
                    sheets: [...document.styleSheets].length
                });
            }
            """);

        var results = await page.RunAxe();
        var failures = results.Violations
            .Where(v => v.Impact is "serious" or "critical")
            .Select(v => $"{v.Id} ({v.Impact}): {v.Help} at {string.Join(" | ", v.Nodes.Select(n => $"{string.Join(" ", n.Target)} => {n.Html}"))}")
            .ToList();

        failures.Should().BeEmpty("axe found serious or critical violations on {0}. Theme: {1}", path, themeState);
    }

    /// <summary>
    ///     MudMenu wraps a custom activator in a role="button" element. The board activators are
    ///     spans on purpose, so no interactive control nests inside that wrapper. This test fails
    ///     when a new menu adds a real button as its activator.
    /// </summary>
    [SkippableFact]
    public async Task Signed_in_board_has_no_nested_interactive_violations()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        var results = await page.RunAxe();
        var failures = results.Violations
            .Where(v => v.Id == "nested-interactive")
            .Select(v => $"{v.Id} ({v.Impact}): {string.Join(" | ", v.Nodes.Select(n => $"{string.Join(" ", n.Target)} => {n.Html}"))}")
            .ToList();

        failures.Should().BeEmpty("a menu activator must not nest an interactive control");
    }
}
