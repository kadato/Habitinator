using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>
///     Screenshot baselines for stable surfaces. Dynamic data such as dates, counters,
///     sync state, and the guest email is masked, so a baseline only changes when the
///     UI changes.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class VisualRegressionCollectionDefinition
{
    public const string Name = "Visual regression";

    private VisualRegressionCollectionDefinition()
    {
    }
}

[Collection(VisualRegressionCollectionDefinition.Name)]
public sealed class VisualRegressionE2ETests
{
    private const int ViewportWidth = 390;
    private const int ViewportHeight = 844;

    internal static string BaselineDirectory { get; } = VisualCapture.FindBaselineDirectory();

    [SkippableTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public async Task Visual_surfaces_match_their_baselines(string theme)
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        await using var context = await NewContextAsync(browser, theme);
        var page = await context.NewPageAsync();

        await page.GotoAsync(
            WebE2E.BaseUrl,
            new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await VisualCapture.SettleAsync(page, theme);
        await VisualCapture.ComparePageAsync(page, "landing", theme, VisualCapture.ChromeMasks(page));

        await page.GotoAsync(
            $"{WebE2E.BaseUrl}/auth/login",
            new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await VisualCapture.SettleAsync(page, theme);
        await VisualCapture.ComparePageAsync(page, "login", theme, VisualCapture.ChromeMasks(page));

        // The demo clone is seeded relative to the real clock, so its due dailies change
        // with the day. Import the fixed fixture and pin the clock, the same way the
        // statistics and upcoming baselines stay absolute.
        await page.Clock.SetFixedTimeAsync(VisualFixture.AnchorInstant);
        await WebE2E.SignInAsGuestAsync(page);
        await VisualFixture.ImportAsync(page);
        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await SelectTabAsync(page, "#board-tab-1");
        await Assertions.Expect(page.Locator(".board-card__title")
                .Filter(new LocatorFilterOptions { HasText = "Morning pages" }).First)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 60_000 });
        await VisualFixture.WaitForMirrorAsync(page);

        // The today strip grows a row when the fixture has overdue items, and that
        // height change moves the board. Hide it for the layout baseline.
        await VisualCapture.HideAsync(page, "hab-visual-hide-today-strip", ".board-today-strip");
        await VisualCapture.SettleAsync(page, theme);
        await VisualCapture.ComparePageAsync(
            page,
            "board",
            theme,
            [.. VisualCapture.ChromeMasks(page), .. BoardMasks(page)]);

        await SelectTabAsync(page, "#board-tab-0");
        var habitCard = page.Locator(".board-card")
            .Filter(new LocatorFilterOptions { HasText = "Practice guitar" })
            .First;
        await Assertions.Expect(habitCard)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 30_000 });
        await VisualCapture.CompareElementAsync(habitCard, "board-habit-card", theme);

        await page.Keyboard.PressAsync("?");
        var dialog = page.Locator(".mud-dialog-container .mud-dialog").First;
        await Assertions.Expect(dialog)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });
        await VisualCapture.SettleAsync(page, theme);
        await VisualCapture.CompareElementAsync(dialog, "help-dialog", theme);
    }

    /// <summary>
    ///     The board is prerendered. A click that lands before the WebAssembly runtime takes over
    ///     is ignored, so retry until the tab reports itself selected.
    /// </summary>
    private static async Task SelectTabAsync(IPage page, string tabSelector)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            await page.Locator(tabSelector).ClickAsync();
            // Blazor renders a true boolean attribute as a bare attribute (empty string)
            // and omits it when false, so presence is the signal.
            var selected = await page.Locator(tabSelector).GetAttributeAsync("aria-selected");
            if (selected is not null && selected != "false")
            {
                return;
            }

            await page.WaitForTimeoutAsync(100);
        }

        throw new TimeoutException($"The tab {tabSelector} did not become selected.");
    }

    [SkippableTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public async Task Statistics_and_upcoming_match_their_baselines_with_fixed_data(string theme)
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        await using var context = await NewContextAsync(browser, theme);
        var page = await context.NewPageAsync();
        await page.Clock.SetFixedTimeAsync(VisualFixture.AnchorInstant);

        await WebE2E.SignInAsGuestAsync(page);
        await VisualFixture.ImportAsync(page);

        // The import writes the server. Reload until the local-first mirror shows the
        // fixture rows, so the stats streaks and the upcoming digest read the same data.
        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await SelectTabAsync(page, "#board-tab-0");
        await Assertions.Expect(page.Locator(".board-card__title")
                .Filter(new LocatorFilterOptions { HasText = "Practice guitar" }).First)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 60_000 });
        await VisualFixture.WaitForMirrorAsync(page);

        // Navigate in-app. A full reload boots a new local-first mirror, and the
        // panel can read it before the background sync has written the fixture.
        await page.GetByRole(AriaRole.Link, new() { Name = "Statistics" }).ClickAsync();
        await Assertions.Expect(page.Locator(".stats-hero-title"))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 30_000 });
        await VisualCapture.SettleAsync(page, theme);

        // The rolling window ends today, so its range and heatmap move daily. The 2025
        // year is complete, so every cell, bar, and KPI in it stays fixed.
        await page.Locator(".stats-filter-trigger[title='Change period']").ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "2025" }).ClickAsync();
        await Assertions.Expect(page.Locator(".stats-hero-subtitle"))
            .ToContainTextAsync(
                "2025/01/01 - 2025/12/31",
                new LocatorAssertionsToContainTextOptions { Timeout = 30_000 });
        await VisualCapture.SettleAsync(page, theme);
        await VisualCapture.ComparePageAsync(page, "stats", theme, VisualCapture.ChromeMasks(page));

        await page.GetByRole(AriaRole.Link, new() { Name = "Upcoming" }).ClickAsync();
        await Assertions.Expect(page.Locator(".upcoming-panel"))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 30_000 });
        await Assertions.Expect(page.GetByText("2026/11/12").First)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 30_000 });
        await Assertions.Expect(page.GetByText("Return library books").First)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 30_000 });
        await VisualCapture.SettleAsync(page, theme);
        await VisualCapture.ComparePageAsync(page, "upcoming", theme, VisualCapture.ChromeMasks(page));
    }

    private static async Task<IBrowserContext> NewContextAsync(IBrowser browser, string theme)
    {
        var context = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = ViewportWidth, Height = ViewportHeight },
            DeviceScaleFactor = 1,
            ColorScheme = theme == "dark" ? ColorScheme.Dark : ColorScheme.Light,
            TimezoneId = "UTC"
        });

        // Render the requested theme from the first response. Without the cookie the server
        // paints dark and the client has to resolve the system theme and reload.
        await context.AddCookiesAsync(
        [
            new Cookie
            {
                Name = "habitinator_theme",
                Value = theme,
                Url = WebE2E.BaseUrl,
                SameSite = SameSiteAttribute.Lax,
            }
        ]);

        return context;
    }

    private static IReadOnlyList<ILocator> BoardMasks(IPage page) =>
    [
        page.Locator(".board-today-strip"),
        page.Locator(".board-count-badge"),
        page.Locator(".board-section-switcher__count"),
        page.Locator(".board-todo-due__date"),
        page.Locator(".board-todo-due__relative"),
        page.Locator(".board-daily-delayed"),
        page.Locator(".board-daily-overdue"),
        page.Locator(".board-habit-counters"),
        page.Locator(".board-streak"),
        page.Locator(".board-focus-chip")
    ];
}
