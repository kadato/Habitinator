using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using App.Shared.RCL.Models;
using App.Web.Auth;

using FluentAssertions;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging.Abstractions;

using ModelContextProtocol;
using ModelContextProtocol.Client;

namespace App.Web.IntegrationTests;

[Collection(nameof(IntegrationCollection))]
public sealed class OAuthEndpointTests(PostgresWebAppFactory factory)
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private HttpClient CreateNoRedirectClient() =>
        factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

    [Fact]
    public async Task ProtectedResourceMetadata_ReturnsCorrectResourceAndScopes()
    {
        var client = factory.CreateClient();
        var response = await client.GetAsync("/.well-known/oauth-protected-resource");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var doc = await response.Content.ReadFromJsonAsync<JsonElement>();
        doc.GetProperty("resource").GetString().Should().EndWith("/mcp");
        doc.GetProperty("authorization_servers").GetArrayLength().Should().BeGreaterThan(0);
        var scopes = doc.GetProperty("scopes_supported").EnumerateArray().Select(s => s.GetString()).ToList();
        scopes.Should().Contain(McpTokenScopes.Full);
        scopes.Should().Contain(McpTokenScopes.TrackingOnly);
        scopes.Should().Contain(McpTokenScopes.ReadOnly);

        var mcpPathResponse = await client.GetAsync("/.well-known/oauth-protected-resource/mcp");
        mcpPathResponse.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AuthorizationServerMetadata_ReturnsStandardEndpoints()
    {
        var client = factory.CreateClient();
        var response = await client.GetAsync("/.well-known/oauth-authorization-server");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var doc = await response.Content.ReadFromJsonAsync<JsonElement>();
        doc.GetProperty("issuer").GetString().Should().NotBeNullOrWhiteSpace();
        doc.GetProperty("authorization_endpoint").GetString().Should().EndWith("/oauth/authorize");
        doc.GetProperty("token_endpoint").GetString().Should().EndWith("/oauth/token");
        doc.GetProperty("registration_endpoint").GetString().Should().EndWith("/oauth/register");

        var codeChallengeMethods = doc.GetProperty("code_challenge_methods_supported")
            .EnumerateArray().Select(s => s.GetString()).ToList();
        codeChallengeMethods.Should().Contain("S256");

        var oidcResponse = await client.GetAsync("/.well-known/openid-configuration");
        oidcResponse.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task DiscoveryMetadata_IgnoresSpoofedHostHeaderOutsideDevelopment()
    {
        var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/.well-known/oauth-protected-resource");
        request.Headers.Host = "evil.example";

        var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var doc = await response.Content.ReadFromJsonAsync<JsonElement>();
        doc.GetProperty("resource").GetString().Should().Be("https://habitinator.app/mcp");
    }

    [Fact]
    public async Task McpWithoutToken_Returns401WithWwwAuthenticateMetadataHeader()
    {
        var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = JsonContent.Create(new
            {
                jsonrpc = "2.0",
                id = 1,
                method = "tools/list",
                @params = new { }
            })
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        response.Headers.WwwAuthenticate.Should().NotBeEmpty();
        var authHeader = response.Headers.WwwAuthenticate.ToString();
        authHeader.Should().Contain("Bearer");
        authHeader.Should().Contain("resource_metadata=");
        authHeader.Should().Contain("/.well-known/oauth-protected-resource");
    }

    [Fact]
    public async Task DynamicClientRegistration_CreatesClient()
    {
        var client = factory.CreateClient();
        var regRequest = new OAuthClientRegistrationRequest(
            ClientName: "Test Desktop AI",
            RedirectUris: ["http://127.0.0.1:45678/callback", "cursor://callback"],
            GrantTypes: ["authorization_code", "refresh_token"],
            ResponseTypes: ["code"],
            TokenEndpointAuthMethod: "none");

        var response = await client.PostAsJsonAsync("/oauth/register", regRequest);
        response.StatusCode.Should().Be(HttpStatusCode.Created);

        var result = await response.Content.ReadFromJsonAsync<OAuthClientRegistrationResponse>(JsonOpts);
        result.Should().NotBeNull();
        result.ClientId.Should().StartWith("client_");
        result.ClientName.Should().Be("Test Desktop AI");
        result.RedirectUris.Should().Contain("http://127.0.0.1:45678/callback");
        result.RedirectUris.Should().Contain("cursor://callback");
    }

    [Fact]
    public async Task AuthorizationCodeFlow_WithPkce_IssuesTokenAndCanCallMcp()
    {
        var client = await CreateSignedInClientAsync();

        // Prepare PKCE
        var verifier = "test-pkce-verifier-string-12345-very-long-and-secure-random-token";
        var challenge = CreateCodeChallenge(verifier);
        const string redirectUri = "http://127.0.0.1:54321/callback";
        const string clientId = "claude-desktop";
        const string state = "random_state_xyz";

        // GET consent screen
        var consentRes = await client.GetAsync($"/oauth/authorize?response_type=code&client_id={clientId}&redirect_uri={Uri.EscapeDataString(redirectUri)}&scope=full&state={state}&code_challenge={challenge}&code_challenge_method=S256");
        consentRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var consentHtml = await consentRes.Content.ReadAsStringAsync();
        consentHtml.Should().Contain("Claude Desktop");
        consentHtml.Should().Contain("Full access");
        consentHtml.Should().Contain("name=\"scope\"");

        // POST consent approve
        var (code, location) = await ApproveAuthorizationAsync(client, clientId, redirectUri, verifier, state: state);
        QueryHelpers.ParseQuery(location.Query)["state"].ToString().Should().Be(state);

        // Token exchange
        var tokenPayload = await ExchangeCodeAsync(client, code, redirectUri, clientId, verifier);
        tokenPayload.AccessToken.Should().NotBeNullOrWhiteSpace();
        tokenPayload.RefreshToken.Should().NotBeNullOrWhiteSpace();
        tokenPayload.TokenType.Should().Be("Bearer");
        tokenPayload.Scope.Should().Be("full");

        // Call MCP using the OAuth access token
        await using var mcp = await CreateMcpClientAsync(tokenPayload.AccessToken);
        await AssertBoardSummaryAsync(mcp);
    }

    [Fact]
    public async Task AuthorizationCodeFlow_PkceVerifierMismatch_Fails()
    {
        var client = await CreateSignedInClientAsync();
        const string verifier = "correct-verifier-string-1234567890-abcdef";
        const string redirectUri = "http://127.0.0.1:54321/callback";
        const string clientId = "cursor";

        var (code, _) = await ApproveAuthorizationAsync(client, clientId, redirectUri, verifier);

        // Pass WRONG verifier
        using var tokenRes = await PostAuthorizationCodeAsync(client, code, redirectUri, clientId, "wrong-verifier-1234567890-xyz");
        tokenRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var errDoc = await tokenRes.Content.ReadFromJsonAsync<JsonElement>();
        errDoc.GetProperty("error").GetString().Should().Be("invalid_grant");
    }

    [Fact]
    public async Task AuthorizationCodeFlow_ReadOnlyScope_BlocksMutations()
    {
        var client = await CreateSignedInClientAsync();
        var verifier = "readonly-verifier-string-1234567890-abcdef";
        const string redirectUri = "http://127.0.0.1:54321/callback";
        const string clientId = "opencode";

        var (code, _) = await ApproveAuthorizationAsync(client, clientId, redirectUri, verifier, McpTokenScopes.ReadOnly);

        var tokenPayload = await ExchangeCodeAsync(client, code, redirectUri, clientId, verifier);
        tokenPayload.Scope.Should().Be(McpTokenScopes.ReadOnly);

        await using var mcp = await CreateMcpClientAsync(tokenPayload.AccessToken);
        await AssertBoardSummaryAsync(mcp);

        // Mutation is blocked
        var act = async () => await mcp.CallToolAsync("create_item", new Dictionary<string, object?>
        {
            ["section"] = "todo",
            ["title"] = "Should Fail"
        });
        await act.Should().ThrowAsync<McpProtocolException>()
            .WithMessage("*read_only*");
    }

    [Fact]
    public async Task RefreshToken_RotatesAndMaintainsAccess()
    {
        var client = await CreateSignedInClientAsync();
        var verifier = "refresh-verifier-string-1234567890-abcdef";
        const string redirectUri = "http://127.0.0.1:54321/callback";
        const string clientId = "claude-desktop";

        var (code, _) = await ApproveAuthorizationAsync(client, clientId, redirectUri, verifier);
        var tokenPayload = await ExchangeCodeAsync(client, code, redirectUri, clientId, verifier);

        // Refresh the token
        var refreshForm = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = tokenPayload.RefreshToken!,
            ["client_id"] = clientId
        };
        using var refreshRes = await PostTokenFormAsync(client, refreshForm);
        refreshRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var refreshedPayload = await refreshRes.Content.ReadFromJsonAsync<OAuthTokenResponse>(JsonOpts);
        refreshedPayload.Should().NotBeNull();
        refreshedPayload.AccessToken.Should().NotBeNullOrWhiteSpace();
        refreshedPayload.RefreshToken.Should().NotBe(tokenPayload.RefreshToken);

        // Verify the old refresh token can no longer be used
        using var oldRefreshRes = await PostTokenFormAsync(client, refreshForm);
        oldRefreshRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Verify new access token works on /mcp
        await using var mcp = await CreateMcpClientAsync(refreshedPayload.AccessToken);
        await AssertBoardSummaryAsync(mcp);
    }

    [Fact]
    public async Task McpAndOAuthMetadata_AllowCrossOriginPreflightForOnlineClients()
    {
        var client = factory.CreateClient();
        foreach (var path in new[] { "/mcp", "/.well-known/oauth-protected-resource", "/.well-known/oauth-authorization-server", "/oauth/token" })
        {
            using var preflight = new HttpRequestMessage(HttpMethod.Options, path);
            preflight.Headers.Add("Origin", "https://gemini.google.com");
            preflight.Headers.Add("Access-Control-Request-Method", path == "/mcp" || path == "/oauth/token" ? "POST" : "GET");
            preflight.Headers.Add("Access-Control-Request-Headers", "authorization,content-type,mcp-protocol-version");

            var response = await client.SendAsync(preflight);
            response.StatusCode.Should().Be(HttpStatusCode.NoContent);
            response.Headers.TryGetValues("Access-Control-Allow-Origin", out var origins).Should().BeTrue();
            origins.Should().Contain("https://gemini.google.com");
        }
    }

    [Fact]
    public async Task AuthorizationCodeFlow_PreservesExistingRedirectQueryParams_AndBasicAuthClientId()
    {
        var client = await CreateSignedInClientAsync();
        var verifier = "gemini-online-pkce-verifier-1234567890-abcdef";
        const string redirectUri = "https://gemini.google.com/oauth/callback?flow=mcp";
        const string clientId = "google-gemini";
        const string state = "state_123";

        var (code, location) = await ApproveAuthorizationAsync(
            client,
            clientId,
            redirectUri,
            verifier,
            scope: "openid full",
            state: state);
        location.ToString().Should().StartWith("https://gemini.google.com/oauth/callback?flow=mcp&code=");
        var query = QueryHelpers.ParseQuery(location.Query);
        query["flow"].ToString().Should().Be("mcp");

        using var tokenReq = new HttpRequestMessage(HttpMethod.Post, "/oauth/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = redirectUri,
                ["code_verifier"] = verifier
            })
        };
        var basicCreds = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:unused-secret"));
        tokenReq.Headers.Authorization = new AuthenticationHeaderValue("Basic", basicCreds);

        using var tokenRes = await client.SendAsync(tokenReq);
        tokenRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var tokenPayload = await tokenRes.Content.ReadFromJsonAsync<OAuthTokenResponse>(JsonOpts);
        tokenPayload!.AccessToken.Should().NotBeNullOrWhiteSpace();
    }

    private async Task<HttpClient> CreateSignedInClientAsync()
    {
        var client = CreateNoRedirectClient();
        var (email, password) = await RegisterUserAsync(client);
        var loginForm = new Dictionary<string, string>
        {
            ["Email"] = email,
            ["Password"] = password
        };
        using var loginRes = await PostFormAsync(client, "/api/auth/cookie-login", loginForm);
        loginRes.StatusCode.Should().Be(HttpStatusCode.Redirect);
        return client;
    }

    private static string CreateCodeChallenge(string verifier) =>
        WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static async Task<(string Code, Uri Location)> ApproveAuthorizationAsync(
        HttpClient client,
        string clientId,
        string redirectUri,
        string verifier,
        string scope = "full",
        string? state = null)
    {
        var form = new Dictionary<string, string>
        {
            ["action"] = "approve",
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri,
            ["scope"] = scope,
            ["code_challenge"] = CreateCodeChallenge(verifier)
        };
        if (state is not null)
        {
            form["state"] = state;
        }

        using var authRes = await PostFormAsync(client, "/oauth/authorize", form);
        authRes.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var location = authRes.Headers.Location;
        location.Should().NotBeNull();
        var resolvedLocation = location;
        resolvedLocation.ToString().Should().StartWith(redirectUri);
        var query = QueryHelpers.ParseQuery(resolvedLocation.Query);
        query.Should().ContainKey("code");
        var code = query["code"].ToString();
        code.Should().NotBeNullOrWhiteSpace();
        return (code, resolvedLocation);
    }

    private static Task<HttpResponseMessage> PostAuthorizationCodeAsync(
        HttpClient client,
        string code,
        string redirectUri,
        string clientId,
        string codeVerifier) =>
        PostTokenFormAsync(client, new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["client_id"] = clientId,
            ["code_verifier"] = codeVerifier
        });

    private static async Task<OAuthTokenResponse> ExchangeCodeAsync(
        HttpClient client,
        string code,
        string redirectUri,
        string clientId,
        string codeVerifier)
    {
        using var tokenRes = await PostAuthorizationCodeAsync(client, code, redirectUri, clientId, codeVerifier);
        tokenRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var payload = await tokenRes.Content.ReadFromJsonAsync<OAuthTokenResponse>(JsonOpts);
        payload.Should().NotBeNull();
        return payload;
    }

    private static Task<HttpResponseMessage> PostTokenFormAsync(HttpClient client, Dictionary<string, string> form) =>
        PostFormAsync(client, "/oauth/token", form);

    private static Task<HttpResponseMessage> PostFormAsync(HttpClient client, string path, Dictionary<string, string> form) =>
        client.PostAsync(path, new FormUrlEncodedContent(form));

    private async Task<McpClient> CreateMcpClientAsync(string accessToken)
    {
        var mcpClientHttp = factory.CreateClient();
        mcpClientHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(mcpClientHttp.BaseAddress!, "/mcp") },
            mcpClientHttp,
            NullLoggerFactory.Instance,
            ownsHttpClient: false);
        return await McpClient.CreateAsync(transport);
    }

    private static async Task AssertBoardSummaryAsync(McpClient mcp)
    {
        var summary = await mcp.CallToolAsync("get_board_summary", new Dictionary<string, object?>());
        summary.IsError.GetValueOrDefault().Should().BeFalse();
    }

    private static async Task<(string Email, string Password)> RegisterUserAsync(HttpClient client)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var email = $"oauth-{suffix}@integration.test";
        const string password = "TestUser1!Aa";

        var registerRes = await client.PostAsJsonAsync(
            "/api/auth/register", new RegisterRequest(email, password));
        registerRes.EnsureSuccessStatusCode();

        return (email, password);
    }
}
