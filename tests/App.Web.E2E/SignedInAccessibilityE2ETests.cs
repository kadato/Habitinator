using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;

using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>Accessibility coverage for settings, statistics, and the AI drawer. The target app must be running.</summary>
public sealed class SignedInAccessibilityE2ETests
{
    [SkippableFact]
    public async Task Guest_settings_sections_pass_axe()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        await page.GotoAsync(
            $"{WebE2E.BaseUrl}/settings",
            new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await Assertions.Expect(page.Locator(".settings-page-wrapper"))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 30_000 });
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Your profile" }))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 15_000 });

        await AssertPagePassesAxeAsync(page, "settings profile");

        foreach (var (section, heading) in new[]
                 {
                     ("Timer", "Pomodoro timer"),
                     ("Notifications", "In-app messages"),
                     ("Account", "Session"),
                     ("AI assistant", "Enable AI assistant"),
                     ("Integrations", "Give an AI client its own token.")
                 })
        {
            await page.Locator(".settings-section-switcher__btn")
                .Filter(new LocatorFilterOptions { HasText = section })
                .ClickAsync();
            await Assertions.Expect(page.GetByText(heading, new() { Exact = false }).First)
                .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 15_000 });
            await AssertPagePassesAxeAsync(page, $"settings {section}");
        }
    }

    [SkippableFact]
    public async Task Guest_statistics_page_passes_axe()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        await page.GotoAsync(
            $"{WebE2E.BaseUrl}/stats",
            new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await Assertions.Expect(page.Locator(".stats-panel"))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 30_000 });
        await Assertions.Expect(page.GetByText("Activity heatmap"))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 15_000 });

        await AssertPagePassesAxeAsync(page, "statistics");
    }

    [SkippableFact]
    public async Task Guest_upcoming_page_passes_axe()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        await page.GotoAsync(
            $"{WebE2E.BaseUrl}/upcoming",
            new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await Assertions.Expect(page.Locator(".upcoming-panel"))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 30_000 });
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Upcoming" }))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 15_000 });

        await AssertPagePassesAxeAsync(page, "upcoming");
    }

    [SkippableFact]
    public async Task Guest_ai_drawer_passes_axe()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        // The top bar is prerendered before the board runtime boots. A click in that
        // window lands on markup without a handler, so wait for a card to prove the
        // board is live before opening the drawer from the top bar.
        await Assertions.Expect(page.Locator(".board-card__title").First)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 60_000 });

        await page.Locator(".app-top-bar__right")
            .GetByRole(AriaRole.Button, new() { Name = "AI assistant" })
            .ClickAsync(new LocatorClickOptions { Timeout = 30_000 });

        var drawer = page.Locator(".ai-drawer-container");
        await Assertions.Expect(drawer).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });

        await WebE2E.AssertNoErrorBannerAsync(page);
        var results = await drawer.RunAxe();
        DescribeFailures(results).Should().BeEmpty("the AI drawer must not have serious or critical axe violations");
    }

    private static async Task AssertPagePassesAxeAsync(IPage page, string label)
    {
        await WebE2E.AssertNoErrorBannerAsync(page);
        var results = await page.RunAxe();
        DescribeFailures(results).Should().BeEmpty("{0} must not have serious or critical axe violations", label);
    }

    private static List<string> DescribeFailures(AxeResult results) =>
        results.Violations
            .Where(v => v.Impact is "serious" or "critical")
            .Select(v => $"{v.Id} ({v.Impact}): {v.Help} at {string.Join(" | ", v.Nodes.Select(n => $"{string.Join(" ", n.Target)} => {n.Html}"))}")
            .ToList();
}
