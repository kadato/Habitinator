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

public sealed class EditHabitDialogScheduleTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly IUserNotifier _notifier = Substitute.For<IUserNotifier>();
    private readonly IBoardDataService _boardData = Substitute.For<IBoardDataService>();
    private readonly IUndoService _undo = Substitute.For<IUndoService>();

    public EditHabitDialogScheduleTests()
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
    public async Task Every_day_starts_with_all_weekday_chips_selected()
    {
        var item = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Read",
            HabitWeekdays = HabitSchedule.EveryDay,
        };

        var provider = await ShowDialogAsync(item);

        foreach (var day in HabitSchedule.AllDays)
        {
            provider.Find($"button[aria-label='{day}']").GetAttribute("aria-pressed").Should().Be("true");
        }
    }

    [Fact]
    public async Task Clearing_a_day_saves_the_remaining_mask()
    {
        var item = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Read",
            HabitWeekdays = HabitSchedule.EveryDay,
        };
        var provider = await ShowDialogAsync(item);
        var expected = HabitSchedule.Normalize(DailyWeekdays.All & ~(1 << (int)DayOfWeek.Monday));

        await provider.InvokeAsync(() => provider.Find("button[aria-label='Monday']").Click());

        await _boardData.Received(1).UpdateHabitAsync(
            item.Id,
            Arg.Is<UpdateHabitArgs>(args => args.Weekdays == expected),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Existing_partial_mask_is_shown_and_toggled()
    {
        var mask = DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday);
        var item = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Read",
            HabitWeekdays = mask,
        };
        var provider = await ShowDialogAsync(item);

        provider.Find("button[aria-label='Monday']").GetAttribute("aria-pressed").Should().Be("true");
        provider.Find("button[aria-label='Tuesday']").GetAttribute("aria-pressed").Should().Be("false");

        await provider.InvokeAsync(() => provider.Find("button[aria-label='Tuesday']").Click());

        await _boardData.Received(1).UpdateHabitAsync(
            item.Id,
            Arg.Is<UpdateHabitArgs>(args => args.Weekdays == (mask | (1 << (int)DayOfWeek.Tuesday))),
            Arg.Any<CancellationToken>());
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
