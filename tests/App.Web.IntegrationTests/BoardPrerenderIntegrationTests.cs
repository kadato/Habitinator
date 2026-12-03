using System.Net;

using FluentAssertions;

using Microsoft.AspNetCore.Mvc.Testing;

namespace App.Web.IntegrationTests;

[Collection(nameof(IntegrationCollection))]
public sealed class BoardPrerenderIntegrationTests(PostgresWebAppFactory factory)
{
    [Fact]
    public async Task Home_page_prerenders_the_board_for_a_signed_in_user()
    {
        var client = await CreateSignedInClientAsync();

        var res = await client.GetAsync("/");
        res.EnsureSuccessStatusCode();
        var html = await res.Content.ReadAsStringAsync();

        html.Should().Contain("data-id=\"", "board rows belong in the first response so the board paints before WebAssembly boots");
        html.Should().NotContain("mud-skeleton", "a signed-in visitor does not see the loading skeleton");
    }

    [Fact]
    public async Task Anonymous_landing_skips_the_blazor_runtime()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var res = await client.GetAsync("/");
        res.EnsureSuccessStatusCode();
        var html = await res.Content.ReadAsStringAsync();

        html.Should().Contain("Try the demo board");
        html.Should().NotContain("src=\"_framework/blazor.web", "the landing is static SSR");
        html.Should().NotContain("href=\"_framework/blazor.web", "the landing is static SSR");
    }

    [Fact]
    public async Task Signed_in_home_loads_the_blazor_runtime()
    {
        var client = await CreateSignedInClientAsync();

        var res = await client.GetAsync("/");
        res.EnsureSuccessStatusCode();
        var html = await res.Content.ReadAsStringAsync();

        html.Should().Contain("src=\"_framework/blazor.web", "the board needs the interactive runtime");
    }

    [Fact]
    public async Task Offline_shell_keeps_the_skeleton()
    {
        var client = await CreateSignedInClientAsync();

        var res = await client.GetAsync("/?offlineShell=1");
        res.EnsureSuccessStatusCode();
        var html = await res.Content.ReadAsStringAsync();

        html.Should().NotContain("data-id=\"", "the cached shell must not freeze board rows from its install time");
        html.Should().Contain("mud-skeleton", "the offline shell reads the local mirror after boot");
        html.Should().Contain("src=\"_framework/blazor.web", "the offline shell must boot the client to read the local mirror");
    }

    private async Task<HttpClient> CreateSignedInClientAsync()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var login = await client.PostAsync("/api/auth/guest-login", null);
        login.StatusCode.Should().Be(HttpStatusCode.Redirect);
        return client;
    }
}
