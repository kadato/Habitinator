using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

using FluentAssertions;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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

        await ConfigureAiAsync(page, provider.BaseUrl);
        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await page.WaitForSelectorAsync(".board-shell", new PageWaitForSelectorOptions { Timeout = 60_000 });
        await Assertions.Expect(page.Locator(".sync-state--ok"))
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

    private static async Task ConfigureAiAsync(IPage page, string endpoint)
    {
        // The first board load persists the detected time zone through the same
        // preferences row. Wait for that writer before changing the AI fields,
        // otherwise its stale copy can overwrite this write.
        await WaitForTimeZoneAsync(page);

        var aiEndpoint = $"{endpoint.TrimEnd('/')}/v1";
        await WriteAiPreferencesAsync(page, aiEndpoint);

        var saved = await ReadPreferencesAsync(page);
        if (!string.Equals(saved["ai"]?["endpoint"]?.GetValue<string>(), aiEndpoint, StringComparison.Ordinal))
        {
            await WriteAiPreferencesAsync(page, aiEndpoint);
            saved = await ReadPreferencesAsync(page);
        }

        // The API write bypasses the client's local-first copy. Mirror it into that
        // copy so the next load does not replace the AI fields with its stale defaults.
        var email = await page.EvaluateAsync<string>(
            "() => document.documentElement.getAttribute('data-user-email') || ''");
        email.Should().NotBeNullOrWhiteSpace("the signed-in guest email scopes the local preferences copy");
        await page.EvaluateAsync<object?>(
            "(args) => localStorage.setItem(args.key, args.value)",
            new { key = $"user_preferences_v1_{email}", value = saved.ToJsonString() });
    }

    private static async Task WaitForTimeZoneAsync(IPage page)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            var preferences = await ReadPreferencesAsync(page);
            if (!string.IsNullOrWhiteSpace(preferences["timeZoneOverrideId"]?.GetValue<string>()))
            {
                return;
            }

            await Task.Delay(200);
        }
    }

    private static async Task<JsonObject> ReadPreferencesAsync(IPage page)
    {
        var read = await page.Context.APIRequest.GetAsync($"{WebE2E.BaseUrl}/api/settings/preferences");
        read.Ok.Should().BeTrue("the guest preferences must load before the AI settings are written");
        return JsonNode.Parse(await read.TextAsync())!.AsObject();
    }

    private static async Task WriteAiPreferencesAsync(IPage page, string endpoint)
    {
        var preferences = await ReadPreferencesAsync(page);
        preferences["ai"] = new JsonObject
        {
            ["enabled"] = true,
            ["provider"] = "OpenCode Go",
            ["endpoint"] = endpoint,
            ["model"] = "mimo-v2.5",
            ["apiKey"] = "e2e-fake-key",
            ["customInstructions"] = ""
        };

        var write = await page.Context.APIRequest.PutAsync(
            $"{WebE2E.BaseUrl}/api/settings/preferences",
            new APIRequestContextOptions { DataObject = preferences });
        write.Ok.Should().BeTrue("the guest must be able to save a loopback provider in Development");
    }

    private sealed class FakeAiProvider : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly ConcurrentQueue<string> _requests;

        private FakeAiProvider(WebApplication app, string baseUrl, ConcurrentQueue<string> requests)
        {
            _app = app;
            BaseUrl = baseUrl;
            _requests = requests;
        }

        public string BaseUrl { get; }

        public IReadOnlyList<string> Requests => [.. _requests];

        public static async Task<FakeAiProvider> StartAsync()
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            var requests = new ConcurrentQueue<string>();

            app.MapGet("/v1/models", () => Results.Json(new
            {
                data = new[] { new { id = "mimo-v2.5" } }
            }));
            app.MapPost("/v1/chat/completions", async (HttpContext context) =>
            {
                using var reader = new StreamReader(context.Request.Body);
                var body = await reader.ReadToEndAsync();
                requests.Enqueue(body);

                var isStreaming = body.Contains("\"stream\":true", StringComparison.OrdinalIgnoreCase) ||
                                  body.Contains("\"stream\": true", StringComparison.OrdinalIgnoreCase);
                if (isStreaming)
                {
                    var delta = JsonSerializer.Serialize(new
                    {
                        choices = new[]
                        {
                            new
                            {
                                delta = new
                                {
                                    role = "assistant",
                                    content = Reply
                                }
                            }
                        }
                    });
                    return Results.Text(
                        "data: " + delta +
                        "\n\ndata: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n",
                        "text/event-stream");
                }

                return Results.Json(new
                {
                    choices = new[]
                    {
                        new
                        {
                            message = new
                            {
                                role = "assistant",
                                content = Reply
                            }
                        }
                    }
                });
            });

            await app.StartAsync();
            var addresses = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!
                .Addresses;
            return new FakeAiProvider(app, addresses.First().TrimEnd('/'), requests);
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
