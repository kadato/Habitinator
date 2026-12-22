#pragma warning disable MUD0012

using App.Shared.RCL.Components;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;

using Bunit;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using MudBlazor;
using MudBlazor.Services;

using NSubstitute;

namespace App.Shared.RCL.Tests;

public sealed class SyncStatusIndicatorTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly TestBoardSyncStatus _boardSync = new();
    private readonly IBoardSyncRequestor _syncRequestor = Substitute.For<IBoardSyncRequestor>();
    private readonly IUserDateFormatService _dateFormat = Substitute.For<IUserDateFormatService>();
    private readonly IUserNotifier _notifier = Substitute.For<IUserNotifier>();

    public SyncStatusIndicatorTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddSingleton<IBoardSyncStatus>(_boardSync);
        _ctx.Services.AddSingleton(_syncRequestor);
        _ctx.Services.AddSingleton(_dateFormat);
        _ctx.Services.AddSingleton(_notifier);
        _dateFormat.Format(Arg.Any<DateTime>()).Returns("2026-10-02");
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public void FullRow_ShowsError_And_Retry_Calls_RequestSync()
    {
        _boardSync.SyncProblemMessage = "boom";
        _boardSync.PendingCount = 2;

        var cut = _ctx.Render<SyncStatusIndicator>(p => p.Add(x => x.IconOnly, false));

        cut.Markup.Should().Contain("Couldn't sync");
        cut.Markup.Should().NotContain("pending");
        var retry = cut.Find(".sync-row__retry");
        retry.TextContent.Should().Contain("Retry");

        retry.Click();

        _syncRequestor.Received(1).RequestSync(Arg.Any<bool>());
    }

    [Fact]
    public void FullRow_Paused_Shows_SyncNow_And_Calls_SyncNowAsync()
    {
        _boardSync.IsPaused = true;
        _boardSync.PendingCount = 2;

        var cut = _ctx.Render<SyncStatusIndicator>(p => p.Add(x => x.IconOnly, false));

        cut.Markup.Should().Contain("Paused");
        var retry = cut.Find(".sync-row__retry");
        retry.TextContent.Should().Contain("Sync now");

        retry.Click();

        _syncRequestor.Received(1).SyncNowAsync(Arg.Any<CancellationToken>());
        _syncRequestor.DidNotReceive().RequestSync(Arg.Any<bool>());
    }

    [Fact]
    public void FullRow_HidesRetry_When_Idle_With_No_Pending()
    {
        var cut = _ctx.Render<SyncStatusIndicator>(p => p.Add(x => x.IconOnly, false));

        cut.FindAll(".sync-row__retry").Should().BeEmpty();
        cut.Markup.Should().Contain("Up to date");
    }

    [Fact]
    public void IconOnly_HidesPendingCount_In_Aria_Label()
    {
        _boardSync.PendingCount = 3;

        var cut = _ctx.Render<SyncStatusIndicator>(p => p.Add(x => x.IconOnly, true));

        var button = cut.Find(".sync-icon-btn");
        button.GetAttribute("aria-label").Should().Contain("Up to date");
        button.GetAttribute("aria-label").Should().NotContain("pending");
        cut.Markup.Should().NotContain("sync-badge");
    }

    [Fact]
    public async Task IconOnly_WithConflicts_OpensDialog_InsteadOfToast()
    {
        _boardSync.RecentConflicts =
        [
            new BoardSyncConflict(
                new DateTimeOffset(2026, 10, 3, 8, 0, 0, TimeSpan.Zero),
                Guid.NewGuid(),
                "Run",
                BoardSyncConflictOutcome.KeptDevice,
                "title")
        ];

        var provider = _ctx.Render<MudDialogProvider>();
        var cut = _ctx.Render<SyncStatusIndicator>(p => p.Add(x => x.IconOnly, true));

        await cut.InvokeAsync(() => cut.Find(".sync-icon-btn").Click());
        await provider.WaitForStateAsync(() => provider.Markup.Contains("Conflicts"), TimeSpan.FromSeconds(5));

        provider.Markup.Should().Contain("Run");
        provider.Markup.Should().Contain("Kept this device");
        await _notifier.DidNotReceive().NotifyAsync(Arg.Any<string>(), Arg.Any<Severity>());
    }

    [Fact]
    public void LocalOnly_ShowsLocalOnlyLabel_And_HidesRetryEvenWhenOffline()
    {
        var session = Substitute.For<IClientSessionProvider>();
        session.IsLoggedIn.Returns(true);
        session.IsLocalOnly.Returns(true);
        session.Email.Returns(LocalOnlyMode.Email);
        _ctx.Services.AddSingleton(session);
        _boardSync.IsOffline = true;
        _boardSync.SyncProblemMessage = "Offline";

        var row = _ctx.Render<SyncStatusIndicator>(p => p.Add(x => x.IconOnly, false));
        var icon = _ctx.Render<SyncStatusIndicator>(p => p.Add(x => x.IconOnly, true));

        row.Markup.Should().Contain("Local only");
        row.FindAll(".sync-row__retry").Should().BeEmpty();
        icon.Find(".sync-icon-btn").GetAttribute("title").Should().Be("Saved on this device only.");
    }

    private sealed class TestBoardSyncStatus : IBoardSyncStatus
    {
        public bool IsOffline { get; set; }
        public bool IsSyncing { get; set; }
        public bool IsPaused { get; set; }
        public DateTimeOffset? LastSyncedUtc { get; set; }
        public int PendingCount { get; set; }
        public string? SyncProblemMessage { get; set; }
        public string? LocalStoreProblem { get; set; }
        public IReadOnlyList<BoardSyncConflict> RecentConflicts { get; set; } = [];

        public IReadOnlyList<BoardSyncConflict> GetRecentConflicts() => RecentConflicts;

#pragma warning disable CS0067
        public event EventHandler? Changed;
#pragma warning restore CS0067
    }
}
