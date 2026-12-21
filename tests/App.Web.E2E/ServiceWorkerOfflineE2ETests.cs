using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>
///     The offline boot replays the whole framework cache, so it runs alone rather than
///     competing with the other browser tests for CPU.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ServiceWorkerOfflineCollectionDefinition
{
    public const string Name = "Service worker offline";

    private ServiceWorkerOfflineCollectionDefinition()
    {
    }
}

/// <summary>
///     Exercises the published service worker: the shell must boot from its cache after a
///     reload with the network off, and a queued log must reach the server after reconnect.
/// </summary>
[Collection(ServiceWorkerOfflineCollectionDefinition.Name)]
public sealed partial class ServiceWorkerOfflineE2ETests
{
    [GeneratedRegex(@"Positive logs (\d+)")]
    private static partial Regex PositiveLogsRegex();
    [SkippableFact]
    public async Task Offline_reload_boots_the_board_and_syncs_a_queued_log()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        var cachedIdentity = await page.EvaluateAsync<string?>(
            "localStorage.getItem('habitinator.auth.user_v1')");
        cachedIdentity.Should().NotBeNullOrWhiteSpace("a signed-in boot stores the local identity");

        await RequireServiceWorkerAsync(page);
        await WaitForShellCacheAsync(page);

        // The first visit installs the worker. The next controlled load fills
        // the framework cache with the fingerprinted runtime and assembly files.
        await page.ReloadAsync(new PageReloadOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle,
            Timeout = 60_000
        });
        await Assertions.Expect(page.Locator(".board-shell")).ToBeVisibleAsync(
            new LocatorAssertionsToBeVisibleOptions { Timeout = 60_000 });
        await WaitForFrameworkCacheAsync(page);

        var logButton = page.Locator("button[aria-label^='Log positive for']").First;
        await Assertions.Expect(logButton).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 45_000 });
        var title = (await logButton.GetAttributeAsync("aria-label"))!
            .Replace("Log positive for ", string.Empty, StringComparison.Ordinal);

        var before = await ReadHabitCounterAsync(page, title);
        before.Should().BeGreaterThanOrEqualTo(0, "the demo habit '{0}' must exist", title);
        await WebE2E.WaitForLocalMirrorAsync(page);

        await context.SetOfflineAsync(true);
        await page.ReloadAsync(new PageReloadOptions
        {
            WaitUntil = WaitUntilState.Commit,
            Timeout = 60_000
        });

        await Assertions.Expect(page).ToHaveURLAsync(
            new Regex(Regex.Escape(WebE2E.BaseUrl) + ".*"),
            new PageAssertionsToHaveURLOptions { Timeout = 60_000 });
        await Assertions.Expect(page.Locator(".board-shell")).ToBeVisibleAsync(
            new LocatorAssertionsToBeVisibleOptions { Timeout = 60_000 });
        await Assertions.Expect(page.Locator(".board-card").Filter(new LocatorFilterOptions { HasText = title }).First)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 60_000 });
        var offlineCounter = await ReadVisibleHabitCounterAsync(page, title);
        offlineCounter.Should().Be(before, "the local mirror must show the last synced counter offline");

        var offlineLogButton = page.GetByRole(
            AriaRole.Button,
            new PageGetByRoleOptions { Name = $"Log positive for {title}" }).First;
        await offlineLogButton.ClickAsync();
        await Assertions.Expect(offlineLogButton).Not.ToHaveAttributeAsync(
            "aria-busy",
            "true",
            new LocatorAssertionsToHaveAttributeOptions { Timeout = 15_000 });
        await Assertions.Expect(page.GetByText($"Positive logs {before + 1}", new PageGetByTextOptions { Exact = false }))
            .ToBeAttachedAsync(new LocatorAssertionsToBeAttachedOptions { Timeout = 15_000 });

        await context.SetOfflineAsync(false);

        var deadline = DateTime.UtcNow.AddSeconds(60);
        var after = before;
        while (DateTime.UtcNow < deadline && after != before + 1)
        {
            await Task.Delay(500);
            try
            {
                after = await ReadHabitCounterAsync(page, title);
            }
            catch (PlaywrightException)
            {
                // The reconnect may race the request. Retry until the deadline.
            }
        }

        after.Should().Be(before + 1, "the log queued offline for '{0}' must reach the server", title);

        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 60_000 });
        var reloaded = await ReadVisibleHabitCounterAsync(page, title);
        reloaded.Should().Be(before + 1, "the synced counter must survive an online reload");
    }

    [SkippableFact]
    public async Task Offline_reload_opens_a_feature_route_without_a_prior_visit()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var browserErrors = new List<string>();
        page.Console += (_, msg) =>
        {
            if (msg.Type == "error")
            {
                browserErrors.Add($"console.error: {msg.Text}");
            }
        };
        page.PageError += (_, error) => browserErrors.Add($"pageerror: {error}");
        await WebE2E.SignInAsGuestAsync(page);

        await RequireServiceWorkerAsync(page);
        await WaitForShellCacheAsync(page);

        await page.ReloadAsync(new PageReloadOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle,
            Timeout = 60_000
        });
        await Assertions.Expect(page.Locator(".board-shell")).ToBeVisibleAsync(
            new LocatorAssertionsToBeVisibleOptions { Timeout = 60_000 });
        await WaitForFrameworkCacheAsync(page);
        await WaitForFeatureCacheAsync(page);

        browserErrors.Clear();
        await context.SetOfflineAsync(true);
        await page.GotoAsync($"{WebE2E.BaseUrl}/stats", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.Commit,
            Timeout = 60_000
        });

        try
        {
            await Assertions.Expect(page.Locator(".stats-panel")).ToBeVisibleAsync(
                new LocatorAssertionsToBeVisibleOptions { Timeout = 60_000 });
        }
        catch (PlaywrightException ex) when (browserErrors.Count > 0)
        {
            throw new PlaywrightException(
                $"{ex.Message}{Environment.NewLine}Browser errors captured during offline /stats navigation:{Environment.NewLine}{string.Join(Environment.NewLine, browserErrors)}",
                ex);
        }
    }

    private static async Task RequireServiceWorkerAsync(IPage page)
    {
        var controlled = await WaitForServiceWorkerAsync(page);
        if (Environment.GetEnvironmentVariable("E2E_REQUIRE_SERVICE_WORKER") == "1")
        {
            controlled.Should().BeTrue(
                "E2E_REQUIRE_SERVICE_WORKER=1 requires the published worker on '{0}'",
                WebE2E.BaseUrl);
        }
        else
        {
            Skip.If(!controlled, "The host does not register the published service worker. Start it with Pwa:RegisterServiceWorker=true.");
        }
    }

    private static async Task<bool> WaitForServiceWorkerAsync(IPage page)
    {
        try
        {
            await page.WaitForFunctionAsync(
                "() => 'serviceWorker' in navigator && navigator.serviceWorker.controller !== null",
                null,
                new PageWaitForFunctionOptions { Timeout = 30_000 });
            return true;
        }
        catch (PlaywrightException)
        {
            return false;
        }
    }

    private static async Task WaitForShellCacheAsync(IPage page)
    {
        await page.WaitForFunctionAsync(
            """
            async () => {
              if (!('caches' in globalThis)) return true;
              const shell = await caches.match('/');
              const boot = await caches.match('/_content/App.Shared.RCL/js/boardLocalStore.js');
              return !!shell && !!boot;
            }
            """,
            null,
            new PageWaitForFunctionOptions { Timeout = 30_000 });
    }

    private static async Task WaitForFrameworkCacheAsync(IPage page)
    {
        await page.WaitForFunctionAsync(
            """
            async () => {
              if (!('caches' in globalThis)) return true;
              for (const name of await caches.keys()) {
                const cache = await caches.open(name);
                const urls = (await cache.keys()).map(request => new URL(request.url).pathname);
                const hasRuntime = urls.some(url => /^\/_framework\/dotnet\..*\.js$/.test(url));
                const hasBoot = urls.some(url => /^\/_framework\/blazor\.web\..*\.js$/.test(url));
                const hasApp = urls.some(url => /^\/_framework\/App\.Web\.Client\..*\.wasm$/.test(url));
                if (hasRuntime && hasBoot && hasApp) return true;
              }
              return false;
            }
            """,
            null,
            new PageWaitForFunctionOptions { Timeout = 30_000 });
    }

    private static async Task WaitForFeatureCacheAsync(IPage page)
    {
        await page.WaitForFunctionAsync(
            """
            async () => {
              if (!('caches' in globalThis)) return true;
              const meta = document.querySelector('meta[name="habitinator-lazy-assets"]');
              const urls = (meta ? meta.content : '/_framework/App.Shared.RCL.Features.wasm')
                .split(/\s+/)
                .filter(Boolean)
                .map(url => new URL(url, location.origin).pathname);
              for (const name of await caches.keys()) {
                const cache = await caches.open(name);
                const keys = new Set((await cache.keys()).map(request => new URL(request.url).pathname));
                if (urls.every(url => keys.has(url))) return true;
              }
              return false;
            }
            """,
            null,
            new PageWaitForFunctionOptions { Timeout = 30_000 });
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

    private static async Task<int> ReadVisibleHabitCounterAsync(IPage page, string title)
    {
        var status = page.Locator(".board-card")
            .Filter(new LocatorFilterOptions { HasText = title })
            .Locator("span[role='status']")
            .First;
        var text = await status.TextContentAsync(new LocatorTextContentOptions { Timeout = 60_000 });
        var match = PositiveLogsRegex().Match(text ?? string.Empty);
        match.Success.Should().BeTrue("the habit card for '{0}' must expose its counter, got '{1}'", title, text);
        return int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }
}
