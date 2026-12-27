#pragma warning disable MUD0012

using App.Shared.RCL.Components;
using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;

using Bunit;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using MudBlazor;
using MudBlazor.Services;

using NSubstitute;

namespace App.Shared.RCL.Tests;

public sealed class DailyYesterdayRetroDialogTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly IUserDateFormatService _dateFormatService = Substitute.For<IUserDateFormatService>();
    private readonly IBoardDataService _boardDataService = Substitute.For<IBoardDataService>();
    private readonly IUserNotifier _notifier = Substitute.For<IUserNotifier>();
    private readonly IBoardSyncRequestor _syncRequestor = Substitute.For<IBoardSyncRequestor>();
    private readonly BoardSyncStatus _boardSync = new();

    public DailyYesterdayRetroDialogTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddSingleton(_dateFormatService);
        _ctx.Services.AddSingleton(_boardDataService);
        _ctx.Services.AddSingleton(_notifier);
        _ctx.Services.AddSingleton(_syncRequestor);
        _ctx.Services.AddSingleton<IBoardSyncStatus>(_boardSync);

        _dateFormatService.Format(Arg.Any<DateOnly>()).Returns("2026-08-11");
        _ctx.Render<MudPopoverProvider>();
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public async Task Renders_Yesterday_Dailies_And_Save_Footer_Button()
    {
        // Arrange
        var daily1 = new DailyItem { Id = Guid.NewGuid(), Title = "Drink 2L Water", IsCompleted = false, Counter = 0 };
        var daily2 = new DailyItem { Id = Guid.NewGuid(), Title = "Read 20 pages", IsCompleted = false, Counter = 0 };
        var yesterday = new DateOnly(2026, 8, 11);

        // Act
        var (provider, _) = await OpenDialogAsync([daily1, daily2], yesterday);

        // Assert
        provider.Markup.Should().Contain("Yesterday");
        provider.Markup.Should().Contain("Drink 2L Water");
        provider.Markup.Should().Contain("Read 20 pages");
        provider.Markup.Should().Contain("Save");
    }

    [Fact]
    public async Task Checking_Item_And_Clicking_Save_Completes_Daily_For_Yesterday()
    {
        // Arrange
        var daily1Id = Guid.NewGuid();
        var daily1 = new DailyItem { Id = daily1Id, Title = "Morning Meditation", IsCompleted = false, Counter = 0 };
        var yesterday = new DateOnly(2026, 8, 11);

        _boardDataService.CompleteDailyForDateAsync(daily1Id, yesterday)
            .Returns(Task.FromResult<DailyItem?>(daily1 with { Counter = 1, DailyLastCompletedOn = yesterday }));

        var (provider, reference) = await OpenDialogAsync([daily1], yesterday);

        // Act
        var row = provider.Find(".daily-yesterday-row");
        await provider.InvokeAsync(() => row.Click());

        var saveBtn = provider.Find(".hab-modal__footer button");
        await provider.InvokeAsync(() => saveBtn.Click());

        var result = await reference.Result;

        // Assert
        result.Should().NotBeNull();
        result.Canceled.Should().BeFalse();
        await _boardDataService.Received(1).CompleteDailyForDateAsync(daily1Id, yesterday);
    }

    [Fact]
    public async Task Checking_Item_And_Clicking_Backdrop_Asks_Before_Discarding()
    {
        // Arrange
        var daily1Id = Guid.NewGuid();
        var daily1 = new DailyItem { Id = daily1Id, Title = "Evening Walk", IsCompleted = false, Counter = 0 };
        var yesterday = new DateOnly(2026, 8, 11);

        _boardDataService.CompleteDailyForDateAsync(daily1Id, yesterday)
            .Returns(Task.FromResult<DailyItem?>(daily1 with { Counter = 1, DailyLastCompletedOn = yesterday }));

        var (provider, reference) = await OpenDialogAsync([daily1], yesterday, DialogDefaults.SmallEditorNoEscape);

        // Act
        var row = provider.Find(".daily-yesterday-row");
        await provider.InvokeAsync(() => row.Click());

        var dialog = provider.FindComponent<MudDialog>();
        await provider.InvokeAsync(() => dialog.Instance.OnBackdropClick.InvokeAsync(null));

        provider.Markup.Should().Contain("Close without saving your checks?");

        var discard = provider.FindAll(".daily-yesterday-discard button")[1];
        await provider.InvokeAsync(() => discard.Click());

        var result = await reference.Result;

        // Assert: the confirmation discards without saving. Only Save commits.
        result.Should().NotBeNull();
        result.Canceled.Should().BeTrue();
        await _boardDataService.DidNotReceive().CompleteDailyForDateAsync(daily1Id, yesterday);
    }

    [Fact]
    public async Task Checking_Item_And_Dismissing_Via_Close_Button_Asks_Before_Discarding()
    {
        // Arrange
        var daily1Id = Guid.NewGuid();
        var daily1 = new DailyItem { Id = daily1Id, Title = "Evening Walk", IsCompleted = false, Counter = 0 };
        var yesterday = new DateOnly(2026, 8, 11);

        _boardDataService.CompleteDailyForDateAsync(daily1Id, yesterday)
            .Returns(Task.FromResult<DailyItem?>(daily1 with { Counter = 1, DailyLastCompletedOn = yesterday }));

        var (provider, reference) = await OpenDialogAsync([daily1], yesterday, DialogDefaults.SmallEditorNoEscape);

        // Act
        var row = provider.Find(".daily-yesterday-row");
        await provider.InvokeAsync(() => row.Click());

        var closeBtn = provider.Find(".hab-modal__close");
        await provider.InvokeAsync(() => closeBtn.Click());

        provider.Markup.Should().Contain("Close without saving your checks?");

        var discard = provider.FindAll(".daily-yesterday-discard button")[1];
        await provider.InvokeAsync(() => discard.Click());

        var result = await reference.Result;

        // Assert: the close button asks, then discards without saving.
        result.Should().NotBeNull();
        result.Canceled.Should().BeTrue();
        await _boardDataService.DidNotReceive().CompleteDailyForDateAsync(daily1Id, yesterday);
    }

    [Fact]
    public async Task Keep_Editing_Hides_The_Discard_Confirmation()
    {
        var daily1 = new DailyItem { Id = Guid.NewGuid(), Title = "Evening Walk", IsCompleted = false, Counter = 0 };
        var yesterday = new DateOnly(2026, 8, 11);

        var (provider, _) = await OpenDialogAsync([daily1], yesterday, DialogDefaults.SmallEditorNoEscape);

        var row = provider.Find(".daily-yesterday-row");
        await provider.InvokeAsync(() => row.Click());

        var closeBtn = provider.Find(".hab-modal__close");
        await provider.InvokeAsync(() => closeBtn.Click());
        provider.Markup.Should().Contain("Close without saving your checks?");

        var keepEditing = provider.FindAll(".daily-yesterday-discard button")[0];
        await provider.InvokeAsync(() => keepEditing.Click());

        provider.Markup.Should().NotContain("Close without saving your checks?");
        provider.Markup.Should().Contain("Save");
    }

    [Fact]
    public async Task Escape_With_Changed_Checks_Asks_Before_Discarding()
    {
        var daily1 = new DailyItem { Id = Guid.NewGuid(), Title = "Evening Walk", IsCompleted = false, Counter = 0 };
        var yesterday = new DateOnly(2026, 8, 11);

        var (provider, _) = await OpenDialogAsync([daily1], yesterday, DialogDefaults.SmallEditorNoEscape);

        var row = provider.Find(".daily-yesterday-row");
        await provider.InvokeAsync(() => row.Click());

        var dialog = provider.FindComponent<MudDialog>();
        await provider.InvokeAsync(() => dialog.Instance.OnKeyDown.InvokeAsync(
            new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" }));

        provider.Markup.Should().Contain("Close without saving your checks?");
    }

    [Fact]
    public async Task Dismissing_Without_Changes_Closes_Without_Confirmation()
    {
        var daily1 = new DailyItem { Id = Guid.NewGuid(), Title = "Evening Walk", IsCompleted = false, Counter = 0 };
        var yesterday = new DateOnly(2026, 8, 11);

        var (provider, reference) = await OpenDialogAsync([daily1], yesterday, DialogDefaults.SmallEditorNoEscape);

        var closeBtn = provider.Find(".hab-modal__close");
        await provider.InvokeAsync(() => closeBtn.Click());

        var result = await reference.Result;

        result.Should().NotBeNull();
        result.Canceled.Should().BeTrue();
        provider.Markup.Should().NotContain("Close without saving your checks?");
    }

    [Fact]
    public async Task Checking_Item_And_Saving_Drains_Board_Sync_When_Requestor_Available()
    {
        // Arrange
        var daily1Id = Guid.NewGuid();
        var daily1 = new DailyItem { Id = daily1Id, Title = "Stretch", IsCompleted = false, Counter = 0 };
        var yesterday = new DateOnly(2026, 8, 11);

        _boardDataService.CompleteDailyForDateAsync(daily1Id, yesterday)
            .Returns(Task.FromResult<DailyItem?>(daily1 with { Counter = 1, DailyLastCompletedOn = yesterday }));

        var (provider, reference) = await OpenDialogAsync([daily1], yesterday);

        // Act
        var row = provider.Find(".daily-yesterday-row");
        await provider.InvokeAsync(() => row.Click());

        var saveBtn = provider.Find(".hab-modal__footer button");
        await provider.InvokeAsync(() => saveBtn.Click());

        var result = await reference.Result;

        // Assert
        result.Should().NotBeNull();
        result.Canceled.Should().BeFalse();
        _syncRequestor.Received(1).RequestSync(Arg.Any<bool>());
    }

    [Fact]
    public async Task No_Items_Checked_And_Saving_Does_Not_Drain_Board_Sync()
    {
        // Arrange
        _syncRequestor.ClearReceivedCalls();
        var daily1Id = Guid.NewGuid();
        var daily1 = new DailyItem { Id = daily1Id, Title = "Stretch", IsCompleted = false, Counter = 0 };
        var yesterday = new DateOnly(2026, 8, 11);

        var (provider, reference) = await OpenDialogAsync([daily1], yesterday);

        // Act
        var saveBtn = provider.Find(".hab-modal__footer button");
        await provider.InvokeAsync(() => saveBtn.Click());

        var result = await reference.Result;

        // Assert
        result.Should().NotBeNull();
        result.Canceled.Should().BeTrue();
        _syncRequestor.DidNotReceive().RequestSync(Arg.Any<bool>());
    }

    [Fact]
    public async Task Checking_Item_And_Saving_Does_Not_Drain_When_Sync_Paused()
    {
        // Arrange
        _boardSync.SetPaused(true);
        try
        {
            var daily1Id = Guid.NewGuid();
            var daily1 = new DailyItem { Id = daily1Id, Title = "Stretch", IsCompleted = false, Counter = 0 };
            var yesterday = new DateOnly(2026, 8, 11);

            _boardDataService.CompleteDailyForDateAsync(daily1Id, yesterday)
                .Returns(Task.FromResult<DailyItem?>(daily1 with { Counter = 1, DailyLastCompletedOn = yesterday }));

            var (provider, reference) = await OpenDialogAsync([daily1], yesterday);

            // Act
            var row = provider.Find(".daily-yesterday-row");
            await provider.InvokeAsync(() => row.Click());

            var saveBtn = provider.Find(".hab-modal__footer button");
            await provider.InvokeAsync(() => saveBtn.Click());

            var result = await reference.Result;

            // Assert
            result.Should().NotBeNull();
            result.Canceled.Should().BeFalse();
            _syncRequestor.DidNotReceive().RequestSync(Arg.Any<bool>());
            await _boardDataService.Received(1).CompleteDailyForDateAsync(daily1Id, yesterday);
        }
        finally
        {
            _boardSync.SetPaused(false);
        }
    }

    private async Task<(IRenderedComponent<MudDialogProvider> Provider, IDialogReference Reference)> OpenDialogAsync(
        IReadOnlyList<DailyItem> items,
        DateOnly dueOn,
        DialogOptions? options = null)
    {
        var provider = _ctx.Render<MudDialogProvider>();
        var dialogService = _ctx.Services.GetRequiredService<IDialogService>();
        var parameters = new DialogParameters<DailyYesterdayRetroDialog>
        {
            { x => x.DueOn, dueOn },
            { x => x.Items, items }
        };

        IDialogReference? dialogRef = null;
        await provider.InvokeAsync(async () =>
        {
            dialogRef = options is null
                ? await dialogService.ShowAsync<DailyYesterdayRetroDialog>(string.Empty, parameters)
                : await dialogService.ShowAsync<DailyYesterdayRetroDialog>(string.Empty, parameters, options);
        });

        var reference = dialogRef ?? throw new InvalidOperationException("DialogRef was null");
        return (provider, reference);
    }
}
