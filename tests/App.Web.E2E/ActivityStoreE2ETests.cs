using System.Text.Json;

using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>
///     Exercises the activity IndexedDB script in a real browser without booting the app.
///     The script is served from the test output, so the check stays independent of the web host.
/// </summary>
public sealed class ActivityStoreE2ETests
{
    [Fact]
    public async Task AppendMany_AndClear_WorkAgainstRealIndexedDb()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();

        var script = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "activityLocalStore.js"));
        await page.RouteAsync("**/*", async route =>
        {
            if (route.Request.Url.EndsWith("/activityLocalStore.js", StringComparison.Ordinal))
            {
                await route.FulfillAsync(new RouteFulfillOptions
                {
                    Body = script,
                    ContentType = "application/javascript"
                });
                return;
            }

            await route.FulfillAsync(new RouteFulfillOptions
            {
                Body = "<!DOCTYPE html><html><body></body></html>",
                ContentType = "text/html"
            });
        });

        await page.GotoAsync("http://activity.test/");
        await page.AddScriptTagAsync(new PageAddScriptTagOptions
        {
            Url = "http://activity.test/activityLocalStore.js"
        });

        var result = await page.EvaluateAsync<JsonElement>(
            """
            async () => {
              const record = (label, date) => JSON.stringify({
                occurredAtUtc: date,
                eventType: 0,
                boardItemId: null,
                durationSeconds: null,
                customLabel: label
              });

              await globalThis.habActivityStore.append('A', record('A1', '2026-01-01T00:00:00Z'));
              await globalThis.habActivityStore.append('B', record('B1', '2026-01-01T01:00:00Z'));
              const aFirst = await globalThis.habActivityStore.readAll('A');

              await globalThis.habActivityStore.appendMany('A', JSON.stringify([
                record('A2', '2026-01-01T02:00:00Z'),
                {
                  occurredAtUtc: '2026-01-01T03:00:00Z',
                  eventType: 0,
                  boardItemId: null,
                  durationSeconds: null,
                  customLabel: 'A3'
                }
              ]));
              const aAll = await globalThis.habActivityStore.readAll('A');

              await globalThis.habActivityStore.clear('A');
              const aAfter = await globalThis.habActivityStore.readAll('A');
              const bAfter = await globalThis.habActivityStore.readAll('B');

              return {
                aFirstCount: aFirst.length,
                aAllCount: aAll.length,
                aOrder: aAll.map(x => JSON.parse(x).customLabel),
                aAfterCount: aAfter.length,
                bAfterCount: bAfter.length
              };
            }
            """);

        result.GetProperty("aFirstCount").GetInt32().Should().Be(1);
        result.GetProperty("aAllCount").GetInt32().Should().Be(3);
        result.GetProperty("aOrder").EnumerateArray().Select(x => x.GetString())
            .Should().Equal("A1", "A2", "A3");
        result.GetProperty("aAfterCount").GetInt32().Should().Be(0);
        result.GetProperty("bAfterCount").GetInt32().Should().Be(1);
    }
}
