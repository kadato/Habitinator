using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

using App.Shared.RCL.Models;

using FluentAssertions;

using Microsoft.AspNetCore.Mvc.Testing;

namespace App.Web.IntegrationTests;

[Collection(nameof(IntegrationCollection))]
public sealed class CalendarFeedIntegrationTests(PostgresWebAppFactory factory)
{
    private static readonly JsonSerializerOptions s_json = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public async Task Feed_Requires_A_Token_And_Serves_A_ReadOnly_Calendar()
    {
        using var anon = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var unauthorized = await anon.GetAsync("/api/calendar-feed/");
        unauthorized.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            because: await unauthorized.Content.ReadAsStringAsync());

        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var token = await RegisterAndSignInAsync(client, "calendar-feed");

        using var createDaily = Authorized(HttpMethod.Post, "/api/board/Daily", token);
        createDaily.Content = JsonContent.Create(new ItemTitleRequest("Calendar daily"));
        (await client.SendAsync(createDaily)).EnsureSuccessStatusCode();

        using var statusRequest = Authorized(HttpMethod.Get, "/api/calendar-feed/", token);
        var statusRes = await client.SendAsync(statusRequest);
        statusRes.EnsureSuccessStatusCode();
        var status = await statusRes.Content.ReadFromJsonAsync<CalendarFeedStatusDto>(s_json);
        status.Should().NotBeNull();
        status.HasActiveToken.Should().BeFalse();

        using var createRequest = Authorized(HttpMethod.Post, "/api/calendar-feed/", token);
        var createRes = await client.SendAsync(createRequest);
        createRes.EnsureSuccessStatusCode();
        var created = await createRes.Content.ReadFromJsonAsync<CalendarFeedTokenDto>(s_json);
        created.Should().NotBeNull();
        created.Url.Should().Contain("/calendar/");
        created.Url.Should().EndWith(".ics");

        var feedPath = new Uri(created.Url).PathAndQuery;
        var feedRes = await anon.GetAsync(feedPath);
        feedRes.EnsureSuccessStatusCode();
        feedRes.Content.Headers.ContentType!.MediaType.Should().Be("text/calendar");
        var calendar = await feedRes.Content.ReadAsStringAsync();
        calendar.Should().Contain("BEGIN:VCALENDAR");
        calendar.Should().Contain("SUMMARY:Calendar daily");

        using var rotateRequest = Authorized(HttpMethod.Post, "/api/calendar-feed/", token);
        var rotateRes = await client.SendAsync(rotateRequest);
        rotateRes.EnsureSuccessStatusCode();
        var rotated = await rotateRes.Content.ReadFromJsonAsync<CalendarFeedTokenDto>(s_json);
        rotated.Should().NotBeNull();
        rotated.Url.Should().NotBe(created.Url);

        (await anon.GetAsync(feedPath)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await anon.GetAsync(new Uri(rotated.Url).PathAndQuery)).EnsureSuccessStatusCode();

        using var deleteRequest = Authorized(HttpMethod.Delete, "/api/calendar-feed/", token);
        (await client.SendAsync(deleteRequest)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await anon.GetAsync(new Uri(rotated.Url).PathAndQuery)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        using var finalStatusRequest = Authorized(HttpMethod.Get, "/api/calendar-feed/", token);
        var finalStatusRes = await client.SendAsync(finalStatusRequest);
        finalStatusRes.EnsureSuccessStatusCode();
        var finalStatus = await finalStatusRes.Content.ReadFromJsonAsync<CalendarFeedStatusDto>(s_json);
        finalStatus.Should().NotBeNull();
        finalStatus.HasActiveToken.Should().BeFalse();
    }

    [Fact]
    public async Task Feed_Rejects_An_Unknown_Token()
    {
        using var client = factory.CreateClient();
        var res = await client.GetAsync("/calendar/not-a-real-token-not-a-real-token-not-a-real.ics");
        res.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static HttpRequestMessage Authorized(HttpMethod method, string path, string token)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private static async Task<string> RegisterAndSignInAsync(HttpClient client, string prefix)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var email = $"{prefix}-{suffix}@integration.test";
        const string password = "TestUser1!Aa";

        var register = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(email, password));
        register.EnsureSuccessStatusCode();

        var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password, RememberMe: false));
        login.EnsureSuccessStatusCode();
        var response = await login.Content.ReadFromJsonAsync<LoginResponse>(s_json);
        return response!.AccessToken;
    }
}
