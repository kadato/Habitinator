#pragma warning disable MUD0012

using App.Shared.RCL.Components;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Bunit;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using MudBlazor.Services;

namespace App.Shared.RCL.Tests;

public sealed class AiAssistantMessageListTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();

    public AiAssistantMessageListTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public void Assistant_message_renders_markdown()
    {
        var entry = new AiChatEntry { Message = AiChatMessage.Assistant("**bold** text", "test-model") };

        var cut = Render([entry]);

        cut.Markup.Should().Contain("<strong>bold</strong>");
    }

    [Fact]
    public void Changed_content_rerenders_instead_of_serving_the_cached_html()
    {
        var entry = new AiChatEntry { Message = AiChatMessage.Assistant("**before**", "test-model") };
        var cut = Render([entry]);
        cut.Markup.Should().Contain("<strong>before</strong>");

        entry.Message.Content = "**after**";
        cut.Render();

        cut.Markup.Should().Contain("<strong>after</strong>");
        cut.Markup.Should().NotContain("<strong>before</strong>");
    }

    private IRenderedComponent<AiAssistantMessageList> Render(AiChatEntry[] entries) =>
        _ctx.Render<AiAssistantMessageList>(parameters => parameters
            .Add(x => x.Entries, entries)
            .Add(x => x.AiEnabled, true)
            .Add(x => x.HasApiKey, true));
}
