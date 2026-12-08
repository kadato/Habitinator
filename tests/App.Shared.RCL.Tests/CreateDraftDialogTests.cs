#pragma warning disable MUD0012

using App.Shared.RCL.Components;
using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Bunit;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using MudBlazor;
using MudBlazor.Services;

using NSubstitute;

namespace App.Shared.RCL.Tests;

public sealed class CreateDraftDialogTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly IUserNotifier _notifier = Substitute.For<IUserNotifier>();
    private readonly IBoardDataService _boardData = Substitute.For<IBoardDataService>();
    private readonly IUndoService _undo = Substitute.For<IUndoService>();

    public CreateDraftDialogTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddSingleton(_notifier);
        _ctx.Services.AddSingleton(_boardData);
        _ctx.Services.AddSingleton(_undo);
        _undo.BeginBatch(Arg.Any<string>()).Returns(Substitute.For<IDisposable>());
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public async Task Closing_new_habit_dialog_with_empty_title_does_not_create_or_delete()
    {
        var provider = _ctx.Render<MudDialogProvider>();
        var dialogs = _ctx.Services.GetRequiredService<IDialogService>();

        var createTask = provider.InvokeAsync(() =>
            BoardItemEditor.CreateAndEditAsync(dialogs, _boardData, BoardSection.Habit));

        await provider.WaitForStateAsync(() => provider.Markup.Contains("New habit"), TimeSpan.FromSeconds(5));
        provider.Markup.Should().NotContain("Title is required");
        provider.Markup.Should().NotContain("Archive");

        await provider.InvokeAsync(() => provider.Find("button[aria-label='Close']").Click());
        var created = await createTask;

        created.Should().BeFalse();
        await _boardData.DidNotReceive().CreateItemAsync(
            Arg.Any<BoardSection>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>());
        await _boardData.DidNotReceive().DeleteItemAsync(
            Arg.Any<BoardSection>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Entering_title_and_closing_creates_item_once_without_placeholder()
    {
        var capturedTitle = string.Empty;
        _boardData.CreateItemAsync(BoardSection.Habit, Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedTitle = call.ArgAt<string>(1);
                var id = call.ArgAt<Guid?>(2) ?? Guid.NewGuid();
                var item = new HabitItem { Id = id, Title = capturedTitle };
                _boardData.GetItemAsync(id, Arg.Any<CancellationToken>()).Returns(Task.FromResult<BoardItem?>(item));
                return Task.FromResult<BoardItem>(item);
            });

        var provider = _ctx.Render<MudDialogProvider>();
        var dialogs = _ctx.Services.GetRequiredService<IDialogService>();

        var createTask = provider.InvokeAsync(() =>
            BoardItemEditor.CreateAndEditAsync(dialogs, _boardData, BoardSection.Habit));

        await provider.WaitForStateAsync(() => provider.Markup.Contains("New habit"), TimeSpan.FromSeconds(5));
        await provider.InvokeAsync(() => provider.Find(".hab-modal__title-input input").Input("Drink water"));
        await provider.InvokeAsync(() => provider.Find("button[aria-label='Close']").Click());

        var created = await createTask;

        created.Should().BeTrue();
        capturedTitle.Should().Be("Drink water");
        await _boardData.Received(1).CreateItemAsync(
            BoardSection.Habit, "Drink water", Arg.Any<Guid?>(), Arg.Any<CancellationToken>());
        await _boardData.DidNotReceive().UpdateHabitAsync(
            Arg.Any<Guid>(), Arg.Any<UpdateHabitArgs>(), Arg.Any<CancellationToken>());
    }
}
