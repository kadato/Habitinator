using System.Text.Json.Nodes;

using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>Points a signed-in guest at a loopback AI provider.</summary>
internal static class AiE2E
{
    public static async Task ConfigureAsync(IPage page, string endpoint)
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
}
