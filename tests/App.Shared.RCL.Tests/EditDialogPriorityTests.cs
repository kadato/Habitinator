#pragma warning disable MUD0012

using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;

using Bunit;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using MudBlazor;
using MudBlazor.Services;

namespace App.Shared.RCL.Tests;

/// <summary>
///     The shared priority control used by the habit, daily, and to-do editors. The parent owns
///     the value, so the control reports a change and nothing else.
/// </summary>
public sealed class EditDialogPriorityTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();

    public EditDialogPriorityTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public void It_renders_the_priority_label()
    {
        var cut = _ctx.Render<EditDialogPriority>(parameters => parameters
            .Add(component => component.Value, BoardPriority.None));

        cut.Markup.Should().Contain("Priority");
        cut.FindComponent<MudSelect<BoardPriority>>().Instance.Value.Should().Be(BoardPriority.None);
    }

    [Fact]
    public async Task Choosing_another_level_reports_it()
    {
        BoardPriority? reported = null;
        var cut = _ctx.Render<EditDialogPriority>(parameters => parameters
            .Add(component => component.Value, BoardPriority.High)
            .Add(component => component.ValueChanged, (BoardPriority value) => reported = value));

        await cut.InvokeAsync(() =>
            cut.FindComponent<MudSelect<BoardPriority>>().Instance.ValueChanged.InvokeAsync(BoardPriority.Urgent));

        reported.Should().Be(BoardPriority.Urgent);
    }

    [Fact]
    public async Task Choosing_the_current_level_reports_nothing()
    {
        BoardPriority? reported = null;
        var cut = _ctx.Render<EditDialogPriority>(parameters => parameters
            .Add(component => component.Value, BoardPriority.High)
            .Add(component => component.ValueChanged, (BoardPriority value) => reported = value));

        await cut.InvokeAsync(() =>
            cut.FindComponent<MudSelect<BoardPriority>>().Instance.ValueChanged.InvokeAsync(BoardPriority.High));

        reported.Should().BeNull();
    }
}
