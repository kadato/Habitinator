using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>Checks that the calendar download produces a real ICS file in the browser.</summary>
public sealed class CalendarExportE2ETests
{
    [SkippableFact]
    public async Task Guest_downloads_a_calendar_file()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        // The export reads the local mirror, not the API. Sign-in can return before the
        // first pull writes rows, and an empty mirror produces a calendar with no events.
        await WebE2E.WaitForLocalMirrorAsync(page);

        await page.GotoAsync(
            $"{WebE2E.BaseUrl}/settings",
            new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await Assertions.Expect(page.Locator(".settings-page-wrapper"))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 30_000 });

        await page.Locator(".settings-section-switcher__btn")
            .Filter(new LocatorFilterOptions { HasText = "Account" })
            .ClickAsync(new LocatorClickOptions { Timeout = 15_000 });
        await Assertions.Expect(page.GetByText("Export your data").First)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 15_000 });

        var download = await page.RunAndWaitForDownloadAsync(async () =>
        {
            await page.GetByRole(AriaRole.Button, new() { Name = "Download calendar" })
                .ClickAsync(new LocatorClickOptions { Timeout = 15_000 });
        });

        download.SuggestedFilename.Should().MatchRegex(@"^habitinator-calendar-\d{8}\.ics$");
        await using var stream = await download.CreateReadStreamAsync();
        using var reader = new StreamReader(stream);
        var ics = await reader.ReadToEndAsync();
        ics.Should().Contain("BEGIN:VCALENDAR");
        ics.Should().Contain("END:VCALENDAR");
        ics.Should().Contain("BEGIN:VEVENT");
        ics.Should().Contain("SUMMARY:Workout");
    }
}
