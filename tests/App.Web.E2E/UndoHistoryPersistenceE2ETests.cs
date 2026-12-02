using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>Replayable undo entries are stored locally, so a reload does not lose them.</summary>
public sealed class UndoHistoryPersistenceE2ETests
{
    [SkippableFact]
    public async Task Undo_history_survives_a_reload_and_still_undoes()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        var waterTitle = page.Locator(".board-card__title", new() { HasTextString = "Drink a glass of water" });
        var readTitle = page.Locator(".board-card__title", new() { HasTextString = "Read 10 minutes" });
        await Assertions.Expect(waterTitle)
            .ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = 30_000 });
        await Assertions.Expect(readTitle)
            .ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = 30_000 });

        await page.Locator("button[aria-label='Select items']")
            .ClickAsync(new LocatorClickOptions { Timeout = 15_000 });
        await page.Locator("button[role='checkbox'][aria-label='Select Drink a glass of water']")
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });
        await page.Locator("button[role='checkbox'][aria-label='Select Read 10 minutes']")
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });
        await page.Locator("button[aria-label='Archive selected items']")
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });
        await Assertions.Expect(waterTitle)
            .ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = 30_000 });
        await Assertions.Expect(readTitle)
            .ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = 30_000 });

        // The reload creates a new UndoService. The entries come back from the local store.
        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await page.WaitForSelectorAsync(".board-shell", new PageWaitForSelectorOptions { Timeout = 60_000 });

        await page.Keyboard.PressAsync("Control+k");
        await page.Locator(".cmd-palette-input").FillAsync("show undo history");
        await page.Locator("#cmd-item-action-undo-history")
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });

        var dialog = page.Locator("[data-dialog-label='Undo history']");
        await Assertions.Expect(dialog)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });

        var undoRow = dialog.Locator(".history-row", new() { HasTextString = "Archive" });
        await Assertions.Expect(undoRow).ToHaveCountAsync(1);

        await undoRow.GetByRole(AriaRole.Button, new() { Name = "Undo", Exact = true })
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });

        await Assertions.Expect(waterTitle)
            .ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = 30_000 });
        await Assertions.Expect(readTitle)
            .ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = 30_000 });
    }
}
