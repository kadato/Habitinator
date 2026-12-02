#pragma warning disable MUD0012

using App.Shared.RCL.Components;
using App.Shared.RCL.Models;

using Bunit;

using FluentAssertions;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

using MudBlazor.Services;

namespace App.Shared.RCL.Tests;

public sealed class AiAssistantToolCardTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();

    public AiAssistantToolCardTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public void Pending_tool_shows_a_confirm_button_and_invokes_the_callback()
    {
        var tool = new AiToolExecution
        {
            ToolName = "bulk_archive",
            Result = "Confirmation required. Nothing was archived.",
            ConfirmationToken = "signed-token",
            ConfirmationPrompt = "Archive 6 items?",
            IsSuccess = true
        };
        AiToolExecution? confirmed = null;
        var cut = _ctx.Render<AiAssistantToolCard>(parameters => parameters
            .Add(x => x.Tools, [tool])
            .Add(x => x.OnConfirmArchive, EventCallback.Factory.Create<AiToolExecution>(
                this, (AiToolExecution value) => confirmed = value)));

        cut.Markup.Should().Contain("Confirm");
        cut.Markup.Should().Contain("Archive 6 items?");
        var button = cut.FindAll("button").First(element => element.TextContent.Contains("Confirm archive", StringComparison.Ordinal));

        button.Click();

        confirmed.Should().BeSameAs(tool);
    }

    [Fact]
    public void Completed_tool_has_no_confirm_button()
    {
        var tool = new AiToolExecution
        {
            ToolName = "bulk_archive",
            Result = "Archived 6 items.",
            IsSuccess = true
        };

        var cut = _ctx.Render<AiAssistantToolCard>(parameters => parameters.Add(x => x.Tools, [tool]));

        cut.Markup.Should().Contain("Success");
        cut.Markup.Should().NotContain("Confirm archive");
    }
}
