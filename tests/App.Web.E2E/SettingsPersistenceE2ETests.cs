using System.Text.Json;

using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>Checks that a settings change reaches the API and comes back after a reload.</summary>
public sealed class SettingsPersistenceE2ETests
{
    [SkippableFact]
    public async Task Notification_toggle_persists_across_reload()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        await OpenNotificationSettingsAsync(page);

        var warningSwitch = WarningSwitch(page);
        var input = warningSwitch.Locator("input[type='checkbox']").First;
        var wasChecked = await input.IsCheckedAsync();
        var expected = !wasChecked;

        await warningSwitch.ClickAsync(new LocatorClickOptions { Timeout = 15_000 });
        await Assertions.Expect(input)
            .ToBeCheckedAsync(new LocatorAssertionsToBeCheckedOptions { Checked = expected, Timeout = 10_000 });

        var deadline = DateTime.UtcNow.AddSeconds(45);
        bool? stored = null;
        while (DateTime.UtcNow < deadline && stored != expected)
        {
            await Task.Delay(500);
            stored = await ReadShowWarningsAsync(page);
        }

        stored.Should().Be(expected, "the notification setting must reach the API");

        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await OpenNotificationSettingsAsync(page);

        var reloadedInput = WarningSwitch(page).Locator("input[type='checkbox']").First;
        await Assertions.Expect(reloadedInput)
            .ToBeCheckedAsync(new LocatorAssertionsToBeCheckedOptions { Checked = expected, Timeout = 30_000 });
    }

    private static ILocator WarningSwitch(IPage page) =>
        page.Locator(".mud-switch")
            .Filter(new LocatorFilterOptions { HasText = "Show warnings" })
            .First;

    private static async Task OpenNotificationSettingsAsync(IPage page)
    {
        if (!page.Url.Contains("/settings", StringComparison.Ordinal))
        {
            await page.GotoAsync(
                $"{WebE2E.BaseUrl}/settings",
                new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        }

        await Assertions.Expect(page.Locator(".settings-page-wrapper"))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 30_000 });

        await page.Locator(".settings-section-switcher__btn")
            .Filter(new LocatorFilterOptions { HasText = "Notifications" })
            .ClickAsync(new LocatorClickOptions { Timeout = 15_000 });
        await Assertions.Expect(page.GetByText("In-app messages").First)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 15_000 });
    }

    private static async Task<bool?> ReadShowWarningsAsync(IPage page)
    {
        var response = await page.Context.APIRequest.GetAsync($"{WebE2E.BaseUrl}/api/settings/notifications");
        if (!response.Ok)
        {
            return null;
        }

        using var document = JsonDocument.Parse(await response.BodyAsync());
        return document.RootElement.TryGetProperty("showWarningToasts", out var value)
            ? value.GetBoolean()
            : null;
    }
}
