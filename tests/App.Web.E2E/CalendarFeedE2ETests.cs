using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>Checks the calendar feed UI, the URL it returns, and the anonymous feed response.</summary>
public sealed class CalendarFeedE2ETests
{
    [SkippableFact]
    public async Task Guest_creates_and_revokes_a_calendar_feed()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        await page.GotoAsync(
            $"{WebE2E.BaseUrl}/settings",
            new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await Assertions.Expect(page.Locator(".settings-page-wrapper"))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 30_000 });

        await page.Locator(".settings-section-switcher__btn")
            .Filter(new LocatorFilterOptions { HasText = "Integrations" })
            .ClickAsync(new LocatorClickOptions { Timeout = 15_000 });
        await Assertions.Expect(page.GetByText("Calendar feed").First)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 15_000 });

        await page.GetByRole(AriaRole.Button, new() { Name = "Create feed URL" })
            .ClickAsync(new LocatorClickOptions { Timeout = 15_000 });

        var urlInput = page.Locator("input[aria-label='Calendar feed URL']");
        await Assertions.Expect(urlInput).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 15_000 });
        var feedUrl = await urlInput.InputValueAsync();
        feedUrl.Should().StartWith(WebE2E.BaseUrl).And.EndWith(".ics");

        var response = await page.Context.APIRequest.GetAsync(feedUrl);
        response.Ok.Should().BeTrue();
        response.Headers.Should().Contain(pair =>
            pair.Key.Equals("content-type", StringComparison.OrdinalIgnoreCase)
            && pair.Value.Contains("text/calendar", StringComparison.Ordinal));
        var calendar = await response.TextAsync();
        calendar.Should().Contain("BEGIN:VCALENDAR");
        calendar.Should().Contain("SUMMARY:Workout");

        await page.GetByRole(AriaRole.Button, new() { Name = "Revoke" })
            .ClickAsync(new LocatorClickOptions { Timeout = 15_000 });
        var confirm = page.Locator(".mud-dialog-container .mud-dialog").Last;
        await confirm.GetByRole(AriaRole.Button, new() { Name = "Revoke" })
            .ClickAsync(new LocatorClickOptions { Timeout = 15_000 });

        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Create feed URL" }))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 15_000 });
        var revoked = await page.Context.APIRequest.GetAsync(feedUrl);
        revoked.Status.Should().Be(404);
    }
}
