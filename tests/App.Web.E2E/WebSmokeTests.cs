using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>Browser smoke tests. Requires a running web app. See README and CI, set E2E_BASE_URL.</summary>
public sealed class WebSmokeTests
{
    [SkippableFact]
    public async Task Home_loads_without_server_error()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();
        using var pw = await Playwright.CreateAsync();
        await using var browser = await pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        var res = await page.GotoAsync($"{WebE2E.BaseUrl}/", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        res.Should().NotBeNull();
        res.Ok.Should().BeTrue(
            $"Home returned HTTP {res.Status} for {WebE2E.BaseUrl}/ - start App.Web (see README / CI job).");
        (await page.ContentAsync()).Should().NotBeNullOrWhiteSpace();
    }

    [SkippableFact]
    public async Task Login_page_reachable()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();
        using var pw = await Playwright.CreateAsync();
        await using var browser = await pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        var res = await page.GotoAsync($"{WebE2E.BaseUrl}/auth/login",
            new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        res.Should().NotBeNull();
        res.Ok.Should().BeTrue($"Login page status {res.Status}. Base: {WebE2E.BaseUrl}");
        await Assertions.Expect(page.Locator("body")).ToContainTextAsync("Sign in", new() { IgnoreCase = true });
    }

    [SkippableFact]
    public async Task Register_page_reachable()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();
        using var pw = await Playwright.CreateAsync();
        await using var browser = await pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        var res = await page.GotoAsync($"{WebE2E.BaseUrl}/auth/register",
            new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        res.Should().NotBeNull();
        res.Ok.Should().BeTrue($"Register page status {res.Status}. Base: {WebE2E.BaseUrl}");
        await Assertions.Expect(page.Locator("body")).ToContainTextAsync("Create account", new() { IgnoreCase = true });
    }
}
