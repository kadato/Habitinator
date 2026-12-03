using Microsoft.Playwright;

using Xunit;

namespace App.Web.E2E;

/// <summary>Checks that a Hungarian browser gets a Hungarian page and a Hungarian interactive board.</summary>
public sealed class LocalizationE2ETests
{
    [SkippableFact]
    public async Task Language_picker_switches_the_web_app_to_Hungarian()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        await using var context = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            Locale = "en-US",
            ViewportSize = new ViewportSize { Width = 390, Height = 844 }
        });
        var page = await context.NewPageAsync();

        await page.GotoAsync(WebE2E.BaseUrl, new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await page.Locator(".guest-login-label").ClickAsync(new LocatorClickOptions { Timeout = 30_000 });
        await page.WaitForSelectorAsync(".board-shell", new PageWaitForSelectorOptions { Timeout = 60_000 });

        await page.GotoAsync($"{WebE2E.BaseUrl}/settings", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await page.Locator(".language-selector").ClickAsync();
        await page.GetByRole(AriaRole.Option, new PageGetByRoleOptions { Name = "Magyar" }).ClickAsync();

        await page.WaitForURLAsync("**/settings", new PageWaitForURLOptions { Timeout = 30_000 });
        await Assertions.Expect(page.Locator("html")).ToHaveAttributeAsync("lang", "hu");
        await Assertions.Expect(page.Locator("h2").Filter(new LocatorFilterOptions { HasText = "Nyelv" }).First)
            .ToBeVisibleAsync();
    }

    [SkippableFact]
    public async Task Hungarian_browser_renders_the_landing_page_and_the_board_in_Hungarian()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        await using var context = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            Locale = "hu-HU",
            ViewportSize = new ViewportSize { Width = 390, Height = 844 }
        });
        var page = await context.NewPageAsync();

        // The retro prompt opens from local state after the first sync. Return today's
        // date for any key with the known prefix before the app reads it, as the other
        // guest tests do.
        await page.AddInitScriptAsync(
            """
            (() => {
              const prefix = 'habitinator.dailyRetro.ymd';
              const original = Storage.prototype.getItem;
              Storage.prototype.getItem = function (key) {
                const value = original.call(this, key);
                if (value || typeof key !== 'string' || !key.startsWith(prefix)) {
                  return value;
                }
                const d = new Date();
                return d.getFullYear() + '-' + String(d.getMonth() + 1).padStart(2, '0') + '-' + String(d.getDate()).padStart(2, '0');
              };
            })();
            """);

        await page.GotoAsync(WebE2E.BaseUrl, new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });

        await Assertions.Expect(page.Locator("html")).ToHaveAttributeAsync("lang", "hu");
        await Assertions.Expect(page.Locator("h1").First).ToContainTextAsync("Üdv");

        await page.Locator(".guest-login-label").ClickAsync(new LocatorClickOptions { Timeout = 30_000 });
        await page.WaitForSelectorAsync(".board-shell", new PageWaitForSelectorOptions { Timeout = 60_000 });
        // The board is rendered by the WebAssembly client. Its section tabs prove the
        // browser applied the Hungarian culture before the first interactive render.
        await Assertions.Expect(page.Locator("[role='tab']").Nth(1)).ToContainTextAsync("Napi teendők");
        await Assertions.Expect(page.Locator("[role='tab']").Nth(2)).ToContainTextAsync("Teendők");
    }
}
