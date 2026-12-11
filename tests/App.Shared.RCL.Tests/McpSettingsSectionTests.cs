#pragma warning disable MUD0012

using App.Shared.RCL.Components;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Bunit;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using MudBlazor;
using MudBlazor.Services;

using NSubstitute;

namespace App.Shared.RCL.Tests;

public sealed class McpSettingsSectionTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly IAccountActionsService _accountActions = Substitute.For<IAccountActionsService>();

    public McpSettingsSectionTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddSingleton(_accountActions);
        _ctx.Services.AddSingleton(Substitute.For<IHttpClientFactory>());
        _ctx.Render<MudPopoverProvider>();
        _accountActions.ListMcpTokensAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<McpTokenInfo>>([]));
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public async Task Renders_issued_tokens_with_scope_and_status()
    {
        var active = new McpTokenInfo(
            Guid.NewGuid(),
            "laptop",
            DateTime.UtcNow.AddDays(-1),
            DateTime.UtcNow.AddDays(30),
            null,
            null,
            McpTokenScopes.Full);
        var revoked = new McpTokenInfo(
            Guid.NewGuid(),
            "old phone",
            DateTime.UtcNow.AddDays(-40),
            DateTime.UtcNow.AddDays(20),
            DateTime.UtcNow.AddDays(-2),
            null,
            McpTokenScopes.ReadOnly);
        _accountActions.ListMcpTokensAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<McpTokenInfo>>([active, revoked]));

        var cut = _ctx.Render<McpSettingsSection>();

        await cut.WaitForAssertionAsync(() => cut.Markup.Should().Contain("Issued tokens (1 active)"));
        cut.Markup.Should().Contain("External AI access (MCP)");
        cut.Markup.Should().Contain("laptop");
        cut.Markup.Should().Contain("Full access");
        cut.Markup.Should().Contain("old phone");
        cut.Markup.Should().Contain("Read only");
        cut.Markup.Should().Contain("Revoked");
    }

    [Fact]
    public async Task Generates_a_token_with_the_selected_scope_and_shows_the_endpoint()
    {
        var expires = DateTime.UtcNow.AddDays(90);
        _accountActions.CreateMcpTokenAsync(Arg.Any<CreateMcpTokenRequest?>(), Arg.Any<CancellationToken>())
            .Returns(new CreateMcpTokenResponse(
                "mcp-token-value",
                expires,
                "https://habitinator.test/api/mcp",
                90,
                Guid.NewGuid(),
                "AI Settings"));

        var cut = _ctx.Render<McpSettingsSection>();
        await cut.FindAll("button").First(b => b.TextContent.Contains("New token")).ClickAsync();

        await cut.WaitForAssertionAsync(() => cut.Markup.Should().Contain("https://habitinator.test/api/mcp"));
        cut.Markup.Should().Contain("mcp-token-value");
        await _accountActions.Received(1).CreateMcpTokenAsync(
            Arg.Is<CreateMcpTokenRequest?>(r => r != null && r.Days == 90 && r.Label == "AI Settings" && r.Scope == McpTokenScopes.Full),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Revokes_a_token_after_confirmation()
    {
        var token = new McpTokenInfo(
            Guid.NewGuid(),
            "laptop",
            DateTime.UtcNow.AddDays(-1),
            DateTime.UtcNow.AddDays(30),
            null);
        _accountActions.ListMcpTokensAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<McpTokenInfo>>([token]));

        var cut = _ctx.Render<McpSettingsSection>();
        await cut.WaitForAssertionAsync(() => cut.Markup.Should().Contain("laptop"));

        await cut.Find("button[aria-label='Revoke token laptop']").ClickAsync();
        await cut.FindAll("button").First(b => b.TextContent.Trim() == "Confirm").ClickAsync();

        await _accountActions.Received(1).RevokeMcpTokenAsync(token.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Shows_endpoint_url_and_gemini_setup_before_generating_token()
    {
        var cut = _ctx.Render<McpSettingsSection>();

        await cut.WaitForAssertionAsync(() => cut.Markup.Should().Contain(McpClientConfigSnippets.FallbackEndpoint));
        cut.Markup.Should().Contain("Gemini and Antigravity");
        cut.Markup.Should().Contain("Connected apps");
        cut.Markup.Should().Contain("mcp_config.json");
    }
}
