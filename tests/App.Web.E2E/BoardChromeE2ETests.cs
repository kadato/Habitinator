using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>Phone board chrome: the column filter menu and the archive entry point.</summary>
public sealed class BoardChromeE2ETests
{
    [SkippableFact]
    public async Task Phone_filter_menu_narrows_the_habit_column()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var context = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 390, Height = 844 }
        });
        var page = await context.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);
        await page.Locator("#board-tab-0").ClickAsync();

        var mobileColumn = page.Locator("#board-tab-panel-0");
        var filterButton = mobileColumn.GetByRole(AriaRole.Button, new() { Name = "Filter Habits: All" });
        await Assertions.Expect(filterButton)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 30_000 });

        // The segmented row is a desktop control. Phones use the menu so the board
        // keeps one row less above the first card.
        await Assertions.Expect(mobileColumn.Locator(".board-filter-toolbar"))
            .ToBeHiddenAsync();

        var before = await mobileColumn.Locator(".board-card").CountAsync();
        before.Should().BeGreaterThan(1, "the demo board needs more than one habit to filter");

        await filterButton.ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new PageGetByRoleOptions { Name = "1-2 logs" })
            .ClickAsync();

        await Assertions.Expect(mobileColumn.GetByRole(AriaRole.Button, new() { Name = "Filter Habits: 1-2 logs" }))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });
        var after = await mobileColumn.Locator(".board-card").CountAsync();
        after.Should().BeLessThan(before, "the 1-2 logs filter must hide strong habits");
    }

    [SkippableFact]
    public async Task Phone_keeps_a_visited_section_mounted_when_it_switches_away()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var context = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 390, Height = 844 }
        });
        var page = await context.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        await page.Locator("#board-tab-2").ClickAsync();
        var todosPanel = page.Locator("#board-tab-panel-2");
        await Assertions.Expect(todosPanel)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 30_000 });
        var todos = await todosPanel.Locator(".board-card").CountAsync();
        todos.Should().BeGreaterThan(0, "the demo board needs a to-do");

        await page.Locator("#board-tab-0").ClickAsync();
        await Assertions.Expect(page.Locator("#board-tab-panel-0"))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });
        await Assertions.Expect(todosPanel)
            .ToBeHiddenAsync(new LocatorAssertionsToBeHiddenOptions { Timeout = 10_000 });
        (await todosPanel.Locator(".board-card").CountAsync()).Should()
            .Be(todos, "switching away must not rebuild the column");

        await page.Locator("#board-tab-2").ClickAsync();
        await Assertions.Expect(todosPanel)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });
    }

    [SkippableFact]
    public async Task Phone_reaches_the_archive_from_the_tags_menu()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var context = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 390, Height = 844 }
        });
        var page = await context.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        // Web and MAUI phones both hide the standalone button, so the menu is the
        // one entry point.
        await Assertions.Expect(page.Locator(".board-stat-strip .board-archive-trigger"))
            .ToBeHiddenAsync();

        await page.Locator(".board-tags-menu-activator .board-trigger-btn").First.ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new PageGetByRoleOptions { Name = "Open archive" })
            .ClickAsync();

        await Assertions.Expect(page.Locator(".mud-dialog-container [data-dialog-label='Archive']"))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 15_000 });
    }
}
