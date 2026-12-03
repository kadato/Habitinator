using System.Net;

using FluentAssertions;

using Microsoft.AspNetCore.Mvc.Testing;

namespace App.Web.IntegrationTests;

[Collection(nameof(IntegrationCollection))]
public sealed class LocalizationIntegrationTests(PostgresWebAppFactory factory)
{
    [Fact]
    public async Task Culture_endpoint_sets_the_cookie_and_returns_to_the_page()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using var response = await client.GetAsync("/api/culture?culture=hu&returnUrl=%2Fsettings");

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location!.ToString().Should().Be("/settings");
        var cookie = response.Headers.GetValues("Set-Cookie").Single();
        cookie.Should().Contain(".AspNetCore.Culture=");
        cookie.Should().Contain("c%3Dhu%7Cuic%3Dhu");
    }

    [Fact]
    public async Task Unknown_culture_falls_back_to_english()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using var response = await client.GetAsync("/api/culture?culture=de-DE&returnUrl=%2Fsettings");

        var cookie = response.Headers.GetValues("Set-Cookie").Single();
        cookie.Should().Contain("c%3Den%7Cuic%3Den");
    }

    [Fact]
    public async Task Culture_endpoint_rejects_an_off_site_return_url()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using var response = await client.GetAsync("/api/culture?culture=hu&returnUrl=https%3A%2F%2Fexample.com");

        response.Headers.Location!.ToString().Should().Be("/");
    }

    [Fact]
    public async Task Accept_Language_renders_the_landing_page_in_Hungarian()
    {
        var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.AcceptLanguage.ParseAdd("hu-HU,hu;q=0.9");

        using var response = await client.SendAsync(request);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        html.Should().Contain("<html lang=\"hu\"");
        html.Should().Contain("Bejelentkezés");
    }

    [Fact]
    public async Task No_language_header_renders_English()
    {
        var client = factory.CreateClient();

        var html = await client.GetStringAsync("/");

        html.Should().Contain("<html lang=\"en\"");
    }
}
