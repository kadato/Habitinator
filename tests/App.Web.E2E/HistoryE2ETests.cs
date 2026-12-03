using Deque.AxeCore.Playwright;

using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>The history dialog can undo and redo a pending change.</summary>
public sealed class HistoryE2ETests
{
    [SkippableFact]
    public async Task History_dialog_undoes_and_redoes_an_archived_card()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        var clientErrors = WebE2E.WatchClientErrors(page);
        await WebE2E.SignInAsGuestAsync(page);

        var waterTitle = page.Locator(".board-card__title", new() { HasTextString = "Drink a glass of water" });
        await Assertions.Expect(waterTitle)
            .ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = 30_000 });

        await page.Locator("button[aria-label='Select items']")
            .ClickAsync(new LocatorClickOptions { Timeout = 15_000 });
        await page.Locator("button[role='checkbox'][aria-label='Select Drink a glass of water']")
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });
        await page.Locator("button[aria-label='Archive selected items']")
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });
        await Assertions.Expect(waterTitle)
            .ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = 30_000 });

        await page.Keyboard.PressAsync("Control+k");
        await page.Locator(".cmd-palette-input").FillAsync("show undo history");
        await page.Locator("#cmd-item-action-undo-history")
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });

        var dialog = page.Locator("[data-dialog-label='Undo history']");
        await Assertions.Expect(dialog)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });

        // Report a client crash as itself. The axe scan below would otherwise trip over the
        // contrast of #blazor-error-ui and describe the symptom instead of the exception.
        await WebE2E.AssertNoClientErrorsAsync(page, clientErrors);

        var axeResults = await page.RunAxe();
        var axeFailures = axeResults.Violations
            .Where(v => v.Impact is "critical" or "serious")
            .Select(v => $"{v.Id} ({v.Impact}): {v.Help} at {string.Join(" | ", v.Nodes.Select(n => $"{string.Join(" ", n.Target)} => {n.Html}"))}")
            .ToList();
        axeFailures.Should().BeEmpty("the history dialog must not add serious or critical axe violations");

        var undoRow = dialog.Locator(".history-row", new() { HasTextString = "Archive" });
        await Assertions.Expect(undoRow).ToHaveCountAsync(1);

        await undoRow.GetByRole(AriaRole.Button, new() { Name = "Undo", Exact = true })
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });
        await Assertions.Expect(waterTitle)
            .ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = 30_000 });

        var redoRow = dialog.Locator(".history-row", new() { HasTextString = "Archive" });
        await Assertions.Expect(redoRow).ToHaveCountAsync(1);
        await redoRow.GetByRole(AriaRole.Button, new() { Name = "Redo", Exact = true })
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });
        await Assertions.Expect(waterTitle)
            .ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = 30_000 });

        await dialog.Locator(".hab-modal__footer button", new() { HasTextString = "Close" })
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });
        await Assertions.Expect(dialog).ToHaveCountAsync(0);

        await WebE2E.AssertNoClientErrorsAsync(page, clientErrors);
    }
}
