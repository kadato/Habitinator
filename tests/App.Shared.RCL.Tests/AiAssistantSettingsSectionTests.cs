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

public sealed class AiAssistantSettingsSectionTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly IUserPreferencesService _preferences = Substitute.For<IUserPreferencesService>();
    private readonly IAiAssistantService _ai = Substitute.For<IAiAssistantService>();

    public AiAssistantSettingsSectionTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddSingleton(_preferences);
        _ctx.Services.AddSingleton(_ai);
        _ctx.Render<MudPopoverProvider>();

        _preferences.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(UserPreferences.CreateDefault()));
        _ai.GetModelsAsync(Arg.Any<AiModelsRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AiModelsResponse { Success = true, Source = "provider" }));
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public async Task Moved_mcp_setup_links_to_integrations()
    {
        var opened = false;
        var cut = _ctx.Render<AiAssistantSettingsSection>(parameters => parameters
            .Add(p => p.OnOpenIntegrations, () => opened = true));

        await cut.WaitForAssertionAsync(() => cut.Markup.Should().Contain("Open Integrations"));
        cut.Markup.Should().Contain("Client setup lives in Integrations.");

        await cut.FindAll("button").First(b => b.TextContent.Contains("Open Integrations")).ClickAsync();

        opened.Should().BeTrue();
    }
}
