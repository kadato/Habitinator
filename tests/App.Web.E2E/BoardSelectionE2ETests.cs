
using Deque.AxeCore.Playwright;

using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>Bulk selection on the board: archive, a tag change, and undo.</summary>
public sealed class BoardSelectionE2ETests
{
    [SkippableFact]
    public async Task Bulk_archive_hides_the_selected_cards_and_undo_brings_them_back()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        var water = page.Locator("button[role='checkbox'][aria-label='Select Drink a glass of water']");
        await page.Locator("button[aria-label='Select items']")
            .ClickAsync(new LocatorClickOptions { Timeout = 15_000 });
        await Assertions.Expect(page.Locator("[role='toolbar'][aria-label='Selected items']"))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });

        await water.ClickAsync(new LocatorClickOptions { Timeout = 10_000 });
        await page.Locator("button[role='checkbox'][aria-label='Select Read 10 minutes']")
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });
        await Assertions.Expect(page.Locator(".board-selection-count"))
            .ToHaveTextAsync("2 selected", new LocatorAssertionsToHaveTextOptions { Timeout = 10_000 });

        var axeResults = await page.RunAxe();
        var axeFailures = axeResults.Violations
            .Where(v => v.Impact is "critical" or "serious")
            .Select(v => $"{v.Id} ({v.Impact}): {v.Help} at {string.Join(" | ", v.Nodes.Select(n => $"{string.Join(" ", n.Target)} => {n.Html}"))}")
            .ToList();
        axeFailures.Should().BeEmpty("selection mode must not add serious or critical axe violations");

        await page.Locator("button[aria-label='Archive selected items']")
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });

        var waterTitle = page.Locator(".board-card__title", new() { HasTextString = "Drink a glass of water" });
        var readTitle = page.Locator(".board-card__title", new() { HasTextString = "Read 10 minutes" });
        await Assertions.Expect(waterTitle).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = 30_000 });
        await Assertions.Expect(readTitle).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = 30_000 });

        await page.Keyboard.PressAsync("Control+z");

        await Assertions.Expect(waterTitle).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = 30_000 });
        await Assertions.Expect(readTitle).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = 30_000 });
    }

    [SkippableFact]
    public async Task Bulk_tag_adds_one_tag_to_every_selected_card()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        await page.Locator("button[aria-label='Select items']")
            .ClickAsync(new LocatorClickOptions { Timeout = 15_000 });
        await page.Locator("button[role='checkbox'][aria-label='Select Drink a glass of water']")
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });
        await page.Locator("button[role='checkbox'][aria-label='Select Read 10 minutes']")
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });

        // Habits have no due date, so the action is not offered at all.
        await Assertions.Expect(page.Locator("button[aria-label='Set the due date for the selected to-dos']"))
            .ToHaveCountAsync(0);

        await page.Locator("button[aria-label='Tag selected items']")
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });

        var dialog = page.Locator("[data-dialog-label='Tag selected items']");
        await Assertions.Expect(dialog).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });
        await dialog.Locator("input").First.FillAsync("bulk-check");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add tags", Exact = true })
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });

        await Assertions.Expect(dialog)
            .ToBeHiddenAsync(new LocatorAssertionsToBeHiddenOptions { Timeout = 20_000 });

        var badges = page.Locator(".board-card__tag-badge__text", new() { HasTextString = "bulk-check" });
        await Assertions.Expect(badges).ToHaveCountAsync(2, new LocatorAssertionsToHaveCountOptions { Timeout = 30_000 });

        // The tag survives a reload, so the write reached the server.
        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await Assertions.Expect(page.Locator(".board-card__tag-badge__text", new() { HasTextString = "bulk-check" }))
            .ToHaveCountAsync(2, new LocatorAssertionsToHaveCountOptions { Timeout = 30_000 });
    }

    [SkippableFact]
    public async Task Bulk_due_date_moves_a_todo_to_tomorrow_and_survives_reload()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        await page.Locator("button[aria-label='Select items']")
            .ClickAsync(new LocatorClickOptions { Timeout = 15_000 });
        await page.Locator("button[role='checkbox'][aria-label='Select Buy groceries']")
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });

        // The due date action is only shown when every selected item is a to-do.
        await page.Locator("button[aria-label='Set the due date for the selected to-dos']")
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });

        var dialog = page.Locator("[data-dialog-label='Set due date']");
        await Assertions.Expect(dialog).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });
        await page.GetByRole(AriaRole.Button, new() { Name = "Tomorrow", Exact = true })
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });
        await page.GetByRole(AriaRole.Button, new() { Name = "Apply", Exact = true })
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });
        await Assertions.Expect(dialog)
            .ToBeHiddenAsync(new LocatorAssertionsToBeHiddenOptions { Timeout = 20_000 });

        var card = page.Locator(".board-card", new() { HasTextString = "Buy groceries" }).First;
        await Assertions.Expect(card.Locator(".board-todo-due"))
            .ToContainTextAsync("Due tomorrow", new LocatorAssertionsToContainTextOptions { Timeout = 30_000 });

        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await Assertions.Expect(page.Locator(".board-card", new() { HasTextString = "Buy groceries" }).First.Locator(".board-todo-due"))
            .ToContainTextAsync("Due tomorrow", new LocatorAssertionsToContainTextOptions { Timeout = 30_000 });
    }

    [SkippableFact]
    public async Task Phone_reaches_selection_from_the_tags_menu_without_sideways_scroll()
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

        // The standalone trigger is hidden on phones, so the Tags menu is the entry.
        await Assertions.Expect(page.Locator(".board-stat-strip .board-select-trigger"))
            .ToBeHiddenAsync();
        await page.Locator(".board-tags-menu-activator .board-trigger-btn").First.ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new PageGetByRoleOptions { Name = "Select items" })
            .ClickAsync();

        await Assertions.Expect(page.Locator("[role='toolbar'][aria-label='Selected items']"))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 15_000 });

        // The first visit starts on the section with work waiting, so pick the first
        // visible card instead of assuming a section.
        await page.Locator(".board-card button[role='checkbox']:visible").First
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });
        await Assertions.Expect(page.Locator(".board-selection-count"))
            .ToHaveTextAsync("1 selected", new LocatorAssertionsToHaveTextOptions { Timeout = 10_000 });

        var overflow = await page.EvaluateAsync<int>(
            "() => Math.max(document.documentElement.scrollWidth, document.body.scrollWidth) - window.innerWidth");
        overflow.Should().BeLessThanOrEqualTo(0, "the selection bar must fit a 390px phone");

        await page.Locator("button[aria-label='Stop selecting']")
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });
        await Assertions.Expect(page.Locator("[role='toolbar'][aria-label='Selected items']"))
            .ToBeHiddenAsync(new LocatorAssertionsToBeHiddenOptions { Timeout = 10_000 });
    }
}
