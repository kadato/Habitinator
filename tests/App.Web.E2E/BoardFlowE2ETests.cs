using System.Text.Json;
using System.Text.RegularExpressions;

using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>Board interactions that cross the editor, the API, and navigation.</summary>
public sealed partial class BoardFlowE2ETests
{
    [GeneratedRegex(@"/$")]
    private static partial Regex RootUrlRegex();

    [SkippableFact]
    public async Task Daily_check_off_reaches_the_server_and_survives_reload()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        var toggle = page.Locator("button[aria-label='Toggle complete for Workout']:visible").First;
        await Assertions.Expect(toggle)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 45_000 });
        await Assertions.Expect(toggle).ToHaveAttributeAsync("aria-pressed", "false");

        var todayProgress = page.Locator(".board-today-strip [role='progressbar'][aria-label^='Dailies today:']");
        var before = ParseDailiesToday(await todayProgress.GetAttributeAsync("aria-label"));
        var expectedLabel = $"Dailies today: {before.Done + 1} of {before.Total} done";

        await toggle.ClickAsync(new LocatorClickOptions { Timeout = 15_000 });
        await Assertions.Expect(todayProgress)
            .ToHaveAttributeAsync("aria-label", expectedLabel, new LocatorAssertionsToHaveAttributeOptions { Timeout = 10_000 });

        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (DateTime.UtcNow < deadline && !await IsDailyCompleteAsync(page, "Workout"))
        {
            await Task.Delay(500);
        }

        (await IsDailyCompleteAsync(page, "Workout"))
            .Should().BeTrue("the completed daily must reach the server");

        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await Assertions.Expect(page.Locator(".board-today-strip [role='progressbar'][aria-label^='Dailies today:']"))
            .ToHaveAttributeAsync("aria-label", expectedLabel,
                new LocatorAssertionsToHaveAttributeOptions { Timeout = 45_000 });
    }

    [SkippableFact]
    public async Task Running_timer_follows_client_navigation_and_the_chip_returns_to_the_board()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        var start = page.Locator("button[aria-label='Start timer']:visible").First;
        await start.ClickAsync(new LocatorClickOptions { Timeout = 45_000 });
        await Assertions.Expect(page.Locator("button[aria-label='Pause timer']:visible").First)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });

        await page.GetByRole(AriaRole.Link, new() { Name = "Statistics" })
            .First.ClickAsync(new LocatorClickOptions { Timeout = 15_000 });
        await page.WaitForURLAsync("**/stats", new PageWaitForURLOptions { Timeout = 15_000 });

        var chip = page.Locator(".global-timer-chip:visible");
        await Assertions.Expect(chip).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 15_000 });
        var before = await chip.Locator(".global-timer-chip__time").InnerTextAsync();

        await Task.Delay(2_000);

        var after = await chip.Locator(".global-timer-chip__time").InnerTextAsync();
        after.Should().NotBe(before, "the timer must keep counting while the user is on another page");

        await chip.ClickAsync();
        await page.WaitForURLAsync(RootUrlRegex(),
            new PageWaitForURLOptions { Timeout = 15_000 });
        await Assertions.Expect(page.Locator("button[aria-label='Pause timer']:visible").First)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });
        await Assertions.Expect(page.Locator(".global-timer-chip")).ToHaveCountAsync(0);
    }

    [SkippableFact]
    public async Task Closing_the_editor_returns_focus_to_the_card_title()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        var title = page.Locator("button.board-card__title:visible").First;
        await Assertions.Expect(title)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 45_000 });
        await title.FocusAsync();
        await title.PressAsync("Enter");

        var dialog = page.Locator("[data-dialog-label='Edit habit']");
        await Assertions.Expect(dialog)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });

        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(dialog)
            .ToBeHiddenAsync(new LocatorAssertionsToBeHiddenOptions { Timeout = 10_000 });

        await Assertions.Expect(title)
            .ToBeFocusedAsync(new LocatorAssertionsToBeFocusedOptions { Timeout = 5_000 });
    }

    private static (int Done, int Total) ParseDailiesToday(string? label)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            label ?? string.Empty,
            @"Dailies today: (\d+) of (\d+) done",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(250));
        match.Success.Should().BeTrue("the today strip must show the daily progress, got '{0}'", label);
        return (int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture),
            int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture));
    }

    private static async Task<bool> IsDailyCompleteAsync(IPage page, string title)
    {
        var response = await page.Context.APIRequest.GetAsync($"{WebE2E.BaseUrl}/api/board");
        response.Ok.Should().BeTrue();
        using var document = JsonDocument.Parse(await response.BodyAsync());
        foreach (var daily in document.RootElement.GetProperty("dailies").EnumerateArray())
        {
            if (daily.GetProperty("title").GetString() == title)
            {
                return daily.GetProperty("isCompleted").GetBoolean();
            }
        }

        return false;
    }
}
