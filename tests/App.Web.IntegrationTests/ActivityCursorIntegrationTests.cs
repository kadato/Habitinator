using System.Net.Http.Headers;
using System.Net.Http.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Remote;

using FluentAssertions;

namespace App.Web.IntegrationTests;

/// <summary>The statistics cursor tracks the user's event log and stays stable on idempotent retries.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ActivityCursorIntegrationTests(PostgresWebAppFactory factory)
{
    [Fact]
    public async Task Cursor_Changes_WhenAnEventIsLogged_And_Not_WhenAReplayIsDeduplicated()
    {
        var client = factory.CreateClient();
        var token = await RegisterAndLoginAsync(client);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var first = await client.GetFromJsonAsync<ActivityStatsCursorDto>(
            "/api/activity/cursor", JsonDefaults.Api);
        first!.EventCount.Should().Be(0);

        var eventId = Guid.NewGuid();
        var log = await client.PostAsJsonAsync(
            "/api/activity/log",
            new ActivityLogRequest(ActivityEventType.HabitPlus, null, null, "Cursor test", eventId),
            JsonDefaults.Api);
        log.EnsureSuccessStatusCode();

        var second = await client.GetFromJsonAsync<ActivityStatsCursorDto>(
            "/api/activity/cursor", JsonDefaults.Api);
        second!.EventCount.Should().Be(1);
        second.Cursor.Should().NotBe(first.Cursor);

        var replay = await client.PostAsJsonAsync(
            "/api/activity/log",
            new ActivityLogRequest(ActivityEventType.HabitPlus, null, null, "Cursor test", eventId),
            JsonDefaults.Api);
        replay.EnsureSuccessStatusCode();

        var third = await client.GetFromJsonAsync<ActivityStatsCursorDto>(
            "/api/activity/cursor", JsonDefaults.Api);
        third!.EventCount.Should().Be(1);
        third.Cursor.Should().Be(second.Cursor);
    }

    private static async Task<string> RegisterAndLoginAsync(HttpClient client)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var email = $"cursor-{suffix}@integration.test";
        const string password = "TestUser1!Aa";

        (await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(email, password)))
            .EnsureSuccessStatusCode();
        var login = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(email, password, RememberMe: false));
        login.EnsureSuccessStatusCode();
        var data = await login.Content.ReadFromJsonAsync<LoginResponse>(JsonDefaults.Api)
                   ?? throw new InvalidOperationException("Empty login response.");
        return data.AccessToken;
    }
}
