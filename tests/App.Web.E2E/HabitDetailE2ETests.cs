using System.Globalization;

using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>The per-habit detail view in the statistics consistency section.</summary>
public sealed class HabitDetailE2ETests
{
    [SkippableFact]
    public async Task Statistics_habit_opens_the_detail_with_streaks_and_periods()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var context = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();

        await WebE2E.SignInAsGuestAsync(page);
        await page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Statistics" })
            .First
            .ClickAsync();

        await Assertions.Expect(page.GetByText("Consistency by item"))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 60_000 });

        var habitButton = page.GetByRole(
            AriaRole.Button,
            new PageGetByRoleOptions { Name = "View streaks and heatmap for Plan the week" });
        await habitButton.ScrollIntoViewIfNeededAsync();
        await habitButton.ClickAsync();

        var dialog = page.Locator(".hab-modal--habit");
        await Assertions.Expect(dialog)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 15_000 });
        await Assertions.Expect(dialog.GetByText("Current streak"))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 15_000 });

        var streak = await dialog.Locator(".habit-detail-streaks").GetAttributeAsync("aria-label");
        streak.Should().Contain("Current streak").And.Contain("Goals met");
        await Assertions.Expect(dialog.Locator(".hab-heatmap-grid-container"))
            .ToBeVisibleAsync();
        var currentYear = DateTime.UtcNow.Year.ToString(CultureInfo.InvariantCulture);
        await Assertions.Expect(
                dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = currentYear, Exact = true }))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });

        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(dialog)
            .ToBeHiddenAsync(new LocatorAssertionsToBeHiddenOptions { Timeout = 10_000 });
    }
}
