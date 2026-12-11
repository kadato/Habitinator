using System.Text.Json;
using System.Text.Json.Nodes;

using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>
///     Streams a six-item <c>bulk_archive</c> tool call from a loopback provider. The tool
///     archives nothing, the drawer shows the confirmation card, and the card survives a reload
///     until the user presses Confirm archive.
/// </summary>
public sealed class AiBulkArchiveE2ETests
{
    private static readonly string[] Titles =
    [
        "AI archive one",
        "AI archive two",
        "AI archive three",
        "AI archive four",
        "AI archive five",
        "AI archive six"
    ];

    [SkippableFact]
    public async Task Bulk_archive_waits_for_the_confirm_button_and_survives_a_reload()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        var itemIds = await CreateTodosAsync(page.Context.APIRequest);
        await using var provider = await FakeAiProvider.StartAsync(body =>
            body.Contains("tool_call_id", StringComparison.Ordinal)
                ? FakeAiSse.Text("The archive is ready. Press Confirm archive in the tool card.")
                : FakeAiSse.ToolCall(
                    "call_archive",
                    "bulk_archive",
                    JsonSerializer.Serialize(new { itemIds })));

        await AiE2E.ConfigureAsync(page, provider.BaseUrl);
        await OpenBoardAsync(page);
        var drawer = await OpenDrawerAsync(page);
        await SendAsync(drawer, "Archive the six AI archive to-dos");

        await Assertions.Expect(drawer.GetByText("Archive 6 items?"))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 30_000 });

        var activeIds = await ReadIdsAsync(page.Context.APIRequest, "api/board");
        activeIds.Should().Contain(itemIds, "the pending card must not archive anything");

        // The drawer persists the thread after the stream ends. Wait for the token on disk
        // before reloading, otherwise the reload can beat the write.
        await page.WaitForFunctionAsync(
            """
            () => {
              const email = (document.documentElement.getAttribute('data-user-email') || '').trim().toLowerCase();
              const key = 'habitinator-ai-threads:' + (email || 'guest');
              return (localStorage.getItem(key) || '').includes('ConfirmationToken');
            }
            """,
            null,
            new PageWaitForFunctionOptions { Timeout = 30_000 });

        await OpenBoardAsync(page);
        drawer = await OpenDrawerAsync(page);

        await Assertions.Expect(drawer.GetByText("Archive 6 items?"))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 30_000 });

        await drawer.GetByRole(AriaRole.Button, new() { Name = "Confirm archive" })
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });

        var confirmedText = await WaitForTextAsync(drawer, "Archived 6 items");
        confirmedText.Should().Contain("Archived 6 items");
        await Assertions.Expect(drawer.GetByRole(AriaRole.Button, new() { Name = "Confirm archive" }))
            .ToHaveCountAsync(0);

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            var remaining = await ReadIdsAsync(page.Context.APIRequest, "api/board");
            if (remaining.Intersect(itemIds).Any())
            {
                await Task.Delay(250);
                continue;
            }

            var archived = await ReadIdsAsync(page.Context.APIRequest, "api/board/archived");
            archived.Should().Contain(itemIds, "the server moved every confirmed item to the archive");
            return;
        }

        throw new Xunit.Sdk.XunitException("The confirmed items were still on the active board after 30 seconds.");
    }

    private static async Task<string> WaitForTextAsync(ILocator locator, string expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        var text = string.Empty;
        while (DateTime.UtcNow < deadline)
        {
            text = await locator.InnerTextAsync();
            if (text.Contains(expected, StringComparison.Ordinal))
            {
                return text;
            }

            await Task.Delay(250);
        }

        return text;
    }

    private static async Task OpenBoardAsync(IPage page)
    {
        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await page.WaitForSelectorAsync(".board-shell", new PageWaitForSelectorOptions { Timeout = 60_000 });
        await Assertions.Expect(page.Locator(".app-top-bar .sync-state--ok"))
            .ToBeAttachedAsync(new LocatorAssertionsToBeAttachedOptions { Timeout = 60_000 });
    }

    private static async Task<ILocator> OpenDrawerAsync(IPage page)
    {
        await page.Locator(".app-top-bar__right")
            .GetByRole(AriaRole.Button, new() { Name = "AI assistant" })
            .ClickAsync(new LocatorClickOptions { Timeout = 30_000 });

        var drawer = page.Locator(".ai-drawer-container");
        await Assertions.Expect(drawer).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });
        return drawer;
    }

    private static async Task SendAsync(ILocator drawer, string message)
    {
        var input = drawer.GetByRole(AriaRole.Textbox, new() { Name = "Message AI assistant" });
        await Assertions.Expect(input).ToBeEnabledAsync(new LocatorAssertionsToBeEnabledOptions { Timeout = 30_000 });
        await input.FillAsync(message);
        var send = drawer.GetByRole(AriaRole.Button, new() { Name = "Send message" });
        await Assertions.Expect(send).ToBeEnabledAsync(new LocatorAssertionsToBeEnabledOptions { Timeout = 15_000 });
        await send.ClickAsync();
    }

    private static async Task<IReadOnlyList<string>> CreateTodosAsync(IAPIRequestContext request)
    {
        var ids = new List<string>(Titles.Length);
        foreach (var title in Titles)
        {
            var response = await request.PostAsync(
                $"{WebE2E.BaseUrl}/api/board/Todo",
                new APIRequestContextOptions { DataObject = new { title } });
            var body = await response.TextAsync();
            response.Ok.Should().BeTrue(
                $"the guest must be able to create '{title}', but the server said {response.Status}: {body}");
            var id = JsonNode.Parse(body)?["id"]?.GetValue<string>();
            id.Should().NotBeNullOrWhiteSpace();
            ids.Add(id);
        }

        return ids;
    }

    private static async Task<IReadOnlyList<string>> ReadIdsAsync(IAPIRequestContext request, string path)
    {
        var response = await request.GetAsync($"{WebE2E.BaseUrl}/{path}");
        response.Ok.Should().BeTrue($"GET {path} must succeed for the signed-in guest");
        var snapshot = JsonNode.Parse(await response.TextAsync())!;
        var ids = new List<string>();
        foreach (var todo in snapshot["todos"]!.AsArray())
        {
            var id = todo?["id"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(id))
            {
                ids.Add(id);
            }
        }

        return ids;
    }
}
