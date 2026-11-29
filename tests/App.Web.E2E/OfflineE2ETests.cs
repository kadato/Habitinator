using System.Text.Json;

using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>Checks that an offline habit log queues locally and reaches the server after reconnect.</summary>
public sealed class OfflineE2ETests
{
    [SkippableFact]
    public async Task Offline_habit_log_reaches_the_server_after_reconnect()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        var logButton = page.Locator("button[aria-label^='Log positive for']").First;
        await Assertions.Expect(logButton).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 45_000 });
        var title = (await logButton.GetAttributeAsync("aria-label"))!
            .Replace("Log positive for ", string.Empty, StringComparison.Ordinal);

        var before = await ReadHabitCounterAsync(page, title);
        before.Should().BeGreaterThanOrEqualTo(0, "the demo habit '{0}' must exist", title);
        await WebE2E.WaitForLocalMirrorAsync(page);

        await page.Context.SetOfflineAsync(true);
        await logButton.ClickAsync();
        await Assertions.Expect(logButton).Not.ToHaveAttributeAsync("aria-busy", "true",
            new LocatorAssertionsToHaveAttributeOptions { Timeout = 10_000 });

        await page.Context.SetOfflineAsync(false);

        var deadline = DateTime.UtcNow.AddSeconds(45);
        var after = before;
        while (DateTime.UtcNow < deadline && after <= before)
        {
            await Task.Delay(500);
            try
            {
                after = await ReadHabitCounterAsync(page, title);
            }
            catch (PlaywrightException)
            {
                // The app may be mid-reload or the request raced the reconnect. Retry.
            }
        }

        after.Should().Be(before + 1, "the queued offline log for '{0}' must reach the server", title);
    }

    private static async Task<int> ReadHabitCounterAsync(IPage page, string title)
    {
        var response = await page.Context.APIRequest.GetAsync($"{WebE2E.BaseUrl}/api/board");
        response.Ok.Should().BeTrue();
        using var document = JsonDocument.Parse(await response.BodyAsync());
        foreach (var habit in document.RootElement.GetProperty("habits").EnumerateArray())
        {
            if (habit.GetProperty("title").GetString() == title)
            {
                return habit.GetProperty("counter").GetInt32();
            }
        }

        return -1;
    }
}
