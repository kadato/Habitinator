using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>Browser back closes the top overlay before it leaves the page, the way the phone gesture does.</summary>
public sealed class BackOverlayE2ETests
{
    [SkippableFact]
    public async Task Back_closes_the_tags_menu_and_stays_on_the_board()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Tags" }).ClickAsync();
        var matchAny = page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Match any" });
        await Assertions.Expect(matchAny)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });

        await page.EvaluateAsync("() => history.back()");

        await Assertions.Expect(matchAny)
            .ToBeHiddenAsync(new LocatorAssertionsToBeHiddenOptions { Timeout = 10_000 });
        new Uri(page.Url).AbsolutePath.Should().Be("/", "closing an overlay must not leave the board");
        await Assertions.Expect(page.Locator("button.board-card__title:visible").First)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });
    }

    [SkippableFact]
    public async Task Back_closes_the_item_editor_and_stays_on_the_board()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        var title = page.Locator("button.board-card__title:visible").First;
        await Assertions.Expect(title)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 45_000 });
        await title.ClickAsync();

        var dialog = page.Locator("[data-dialog-label='Edit habit']");
        await Assertions.Expect(dialog)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });

        await page.EvaluateAsync("() => history.back()");

        await Assertions.Expect(dialog)
            .ToBeHiddenAsync(new LocatorAssertionsToBeHiddenOptions { Timeout = 10_000 });
        new Uri(page.Url).AbsolutePath.Should().Be("/", "closing an overlay must not leave the board");
    }
}
