using System.Collections.Concurrent;

using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>Proves the route-only assembly is fetched on demand, not with the board boot.</summary>
public sealed class LazyFeatureAssemblyE2ETests
{
    [SkippableFact]
    public async Task Feature_assembly_loads_only_after_a_feature_route_is_opened()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        var featureRequests = new ConcurrentBag<string>();
        page.Request += (_, request) =>
        {
            if (request.Url.Contains("App.Shared.RCL.Features", StringComparison.Ordinal)
                && (request.Url.Contains(".wasm", StringComparison.OrdinalIgnoreCase)
                    || request.Url.Contains(".dll", StringComparison.OrdinalIgnoreCase)))
            {
                featureRequests.Add(request.Url);
            }
        };

        await WebE2E.SignInAsGuestAsync(page);
        await Assertions.Expect(page.Locator(".board-shell"))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 60_000 });

        featureRequests.Should().BeEmpty("the board must not download the settings, statistics, or upcoming assembly");

        await page.GetByRole(AriaRole.Link, new() { Name = "Statistics" })
            .First.ClickAsync(new LocatorClickOptions { Timeout = 15_000 });
        await page.WaitForURLAsync("**/stats", new PageWaitForURLOptions { Timeout = 15_000 });
        await Assertions.Expect(page.Locator(".stats-panel"))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 30_000 });

        featureRequests.Should().NotBeEmpty("the statistics route must load the feature assembly");
    }
}
