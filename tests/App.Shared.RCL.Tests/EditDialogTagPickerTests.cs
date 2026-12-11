#pragma warning disable MUD0012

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

public sealed class EditDialogTagPickerTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly IUserNotifier _notifier = Substitute.For<IUserNotifier>();
    private readonly IBoardDataService _boardData = Substitute.For<IBoardDataService>();
    private readonly IBoardReadService _boardRead = Substitute.For<IBoardReadService>();
    private readonly IUndoService _undo = Substitute.For<IUndoService>();

    public EditDialogTagPickerTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddSingleton(_notifier);
        _ctx.Services.AddSingleton(_boardData);
        _ctx.Services.AddSingleton(_boardRead);
        _ctx.Services.AddSingleton(_undo);

        _undo.BeginBatch(Arg.Any<string>()).Returns(Substitute.For<IDisposable>());
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public async Task Habit_Dialog_Shows_The_Items_Tags_And_Removing_A_Chip_Saves_Without_It()
    {
        var item = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Read",
            Tags = "alpha,home",
            HabitWeekdays = HabitSchedule.EveryDay,
        };
        var provider = await ShowDialogAsync(item);

        provider.FindAll(".habit-tag-chip__text").Select(e => e.TextContent.Trim()).Should().Equal("alpha", "home");

        await provider.InvokeAsync(() => provider.FindAll(".habit-tag-chip__remove")[0].Click());
        await provider.WaitForAssertionAsync(async () =>
            await _boardData.Received(1).UpdateHabitAsync(
                item.Id,
                Arg.Is<UpdateHabitArgs>(args => args.Tags == "home"),
                Arg.Any<CancellationToken>()));
        provider.FindAll(".habit-tag-chip__text").Select(e => e.TextContent.Trim()).Should().Equal("home");

        await provider.InvokeAsync(() => provider.Find(".habit-tag-chip__remove").Click());
        await provider.WaitForAssertionAsync(async () =>
            await _boardData.Received(1).UpdateHabitAsync(
                item.Id,
                Arg.Is<UpdateHabitArgs>(args => args.Tags == null),
                Arg.Any<CancellationToken>()));
        provider.FindAll(".habit-tag-chip").Should().BeEmpty();
    }

    private async Task<IRenderedComponent<MudDialogProvider>> ShowDialogAsync(HabitItem item)
    {
        _boardData.UpdateHabitAsync(Arg.Any<Guid>(), Arg.Any<UpdateHabitArgs>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(item));

        var provider = _ctx.Render<MudDialogProvider>();
        var dialogs = _ctx.Services.GetRequiredService<IDialogService>();
        var parameters = new DialogParameters<EditHabitDialog> { { x => x.Item, item } };

        await provider.InvokeAsync(async () => await dialogs.ShowAsync<EditHabitDialog>(string.Empty, parameters));
        await provider.WaitForStateAsync(() => provider.Markup.Contains("Due days"), TimeSpan.FromSeconds(5));
        return provider;
    }
}
