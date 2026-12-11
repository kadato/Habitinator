using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>
///     Runs a full assistant turn against a local OpenAI-compatible provider. Development
///     allows a loopback provider, so the test exercises the real server chat path and drawer.
/// </summary>
public sealed class AiConversationE2ETests
{
    private const string Reply = "The fake provider says hello.";

    [SkippableFact]
    public async Task Guest_conversation_reaches_the_provider_and_renders_the_reply()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        await using var provider = await FakeAiProvider.StartAsync();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        await AiE2E.ConfigureAsync(page, provider.BaseUrl);
        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await page.WaitForSelectorAsync(".board-shell", new PageWaitForSelectorOptions { Timeout = 60_000 });
        await Assertions.Expect(page.Locator(".app-top-bar .sync-state--ok"))
            .ToBeAttachedAsync(new LocatorAssertionsToBeAttachedOptions { Timeout = 60_000 });

        await page.Locator(".app-top-bar__right")
            .GetByRole(AriaRole.Button, new() { Name = "AI assistant" })
            .ClickAsync(new LocatorClickOptions { Timeout = 30_000 });

        var drawer = page.Locator(".ai-drawer-container");
        await Assertions.Expect(drawer).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });

        var input = drawer.GetByRole(AriaRole.Textbox, new() { Name = "Message AI assistant" });
        await Assertions.Expect(input).ToBeEnabledAsync(new LocatorAssertionsToBeEnabledOptions { Timeout = 30_000 });
        await input.FillAsync("Say hello");
        var send = drawer.GetByRole(AriaRole.Button, new() { Name = "Send message" });
        await Assertions.Expect(send).ToBeEnabledAsync(new LocatorAssertionsToBeEnabledOptions { Timeout = 15_000 });
        await send.ClickAsync();

        await Assertions.Expect(drawer.Locator(".ai-message--assistant").Last)
            .ToContainTextAsync(Reply, new LocatorAssertionsToContainTextOptions { Timeout = 30_000 });
        await Assertions.Expect(input).ToBeEnabledAsync(new LocatorAssertionsToBeEnabledOptions { Timeout = 30_000 });

        var firstRequest = provider.Requests.Should().ContainSingle().Subject;
        firstRequest.Should().Contain("Say hello");

        await input.FillAsync("What did I just say?");
        await Assertions.Expect(send).ToBeEnabledAsync(new LocatorAssertionsToBeEnabledOptions { Timeout = 15_000 });
        await send.ClickAsync();

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline && provider.Requests.Count < 2)
        {
            await Task.Delay(100);
        }

        var requests = provider.Requests;
        requests.Should().HaveCountGreaterThanOrEqualTo(2, "the second turn must reach the provider");
        requests[1].Should().Contain("Say hello").And.Contain(Reply);
    }
}
