using App.Shared.RCL.Components;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;

using Bunit;

using Microsoft.Extensions.DependencyInjection;

using MudBlazor;

using NSubstitute;

namespace App.Shared.RCL.Tests;

public sealed class GlobalSyncAlertHostTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly TestBoardSyncStatus _boardSync = new();
    private readonly IUserNotifier _notifier = Substitute.For<IUserNotifier>();
    private readonly TestNotificationSettingsService _settingsService = new();

    public GlobalSyncAlertHostTests()
    {
        _ctx.Services.AddSingleton<IBoardSyncStatus>(_boardSync);
        _ctx.Services.AddSingleton<IUserNotifier>(_notifier);
        _ctx.Services.AddSingleton<INotificationSettingsService>(_settingsService);
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public async Task Alerts_On_Offline_Transition_When_Enabled()
    {
        // Arrange - alerts on, start online
        _settingsService.Settings = new NotificationSettings { SyncFailureAlertsEnabled = true };
        _boardSync.IsOffline = false;
        var cut = _ctx.Render<GlobalSyncAlertHost>();

        // Act - transition to offline
        _boardSync.IsOffline = true;
        await cut.InvokeAsync(_boardSync.RaiseChanged);

        // Assert - one offline toast, then silence until the next transition
        await cut.WaitForAssertionAsync(async () => await _notifier.Received(1).NotifyAsync(
            "You're offline",
            Severity.Warning));
    }

    [Fact]
    public async Task Alerts_On_Online_Transition_When_Enabled()
    {
        // Arrange - online transitions are now dot-only
        _settingsService.Settings = new NotificationSettings { SyncFailureAlertsEnabled = true };
        _boardSync.IsOffline = true;
        var cut = _ctx.Render<GlobalSyncAlertHost>();

        // Act - transition to online
        _boardSync.IsOffline = false;
        await cut.InvokeAsync(_boardSync.RaiseChanged);

        // Assert - no toast
        await _notifier.DidNotReceive().NotifyAsync(Arg.Any<string>(), Arg.Any<Severity>());
    }

    [Fact]
    public async Task Alerts_On_Sync_Problem_Transition_When_Enabled()
    {
        // Arrange - alerts on, start with no problem
        _settingsService.Settings = new NotificationSettings { SyncFailureAlertsEnabled = true };
        _boardSync.SyncProblemMessage = null;
        var cut = _ctx.Render<GlobalSyncAlertHost>();

        // Act - transition to sync problem
        _boardSync.SyncProblemMessage = "Stuck outbox item.";
        await cut.InvokeAsync(_boardSync.RaiseChanged);

        // Assert - one short error toast, never the raw problem text
        await cut.WaitForAssertionAsync(async () => await _notifier.Received(1).NotifyAsync(
            "Couldn't sync",
            Severity.Error));
    }

    [Fact]
    public async Task Alerts_On_Sync_Problem_Resolved_Transition_When_Enabled()
    {
        // Arrange - resolved transitions no longer toast; false resolved when server is still down is suppressed
        _settingsService.Settings = new NotificationSettings { SyncFailureAlertsEnabled = true };
        _boardSync.SyncProblemMessage = "Stuck outbox item.";
        var cut = _ctx.Render<GlobalSyncAlertHost>();

        // Act - transition to null, meaning resolved
        _boardSync.SyncProblemMessage = null;
        await cut.InvokeAsync(_boardSync.RaiseChanged);

        // Assert - no success toast; dot simply returns to ok/idle
        await _notifier.DidNotReceive().NotifyAsync(Arg.Any<string>(), Arg.Any<Severity>());
    }

    [Fact]
    public async Task Suppress_Problem_Toast_If_Offline_Reporting()
    {
        // Arrange - alerts on, start online with no problem
        _settingsService.Settings = new NotificationSettings { SyncFailureAlertsEnabled = true };
        _boardSync.IsOffline = false;
        _boardSync.SyncProblemMessage = null;
        var cut = _ctx.Render<GlobalSyncAlertHost>();

        // Act - transition to offline and offline problem message simultaneously
        _boardSync.IsOffline = true;
        _boardSync.SyncProblemMessage = "Offline - board changes stay on this device until you reconnect.";
        await cut.InvokeAsync(_boardSync.RaiseChanged);

        // Assert - the offline toast fires, and the error toast stays suppressed
        await cut.WaitForAssertionAsync(async () => await _notifier.Received(1).NotifyAsync(
            "You're offline",
            Severity.Warning));
        await _notifier.DidNotReceive().NotifyAsync(
            "Couldn't sync",
            Arg.Any<Severity>());
    }

    [Fact]
    public async Task No_Alerts_When_Paused()
    {
        // Arrange - pausing is intentional, not a sync failure
        _settingsService.Settings = new NotificationSettings { SyncFailureAlertsEnabled = true };
        _boardSync.IsPaused = false;
        _boardSync.SyncProblemMessage = null;
        var cut = _ctx.Render<GlobalSyncAlertHost>();

        // Act - transition to paused with the paused problem message
        _boardSync.IsPaused = true;
        _boardSync.SyncProblemMessage = "Auto-sync is off.";
        await cut.InvokeAsync(_boardSync.RaiseChanged);

        // Assert - no error toast for the intentional pause
        await _notifier.DidNotReceive().NotifyAsync(Arg.Any<string>(), Arg.Any<Severity>());
    }

    [Fact]
    public async Task No_Alerts_When_Disabled()
    {
        // Arrange
        _settingsService.Settings = new NotificationSettings { SyncFailureAlertsEnabled = false };
        _boardSync.IsOffline = false;
        var cut = _ctx.Render<GlobalSyncAlertHost>();

        // Act - transition to offline
        _boardSync.IsOffline = true;
        await cut.InvokeAsync(_boardSync.RaiseChanged);

        // Assert
        await _notifier.DidNotReceive().NotifyAsync(Arg.Any<string>(), Arg.Any<Severity>());
    }

    [Fact]
    public async Task Does_Not_Alert_After_Dispose()
    {
        // Arrange
        _settingsService.Settings = new NotificationSettings { SyncFailureAlertsEnabled = true };
        _boardSync.IsOffline = false;
        var cut = _ctx.Render<GlobalSyncAlertHost>();

        // Act
        cut.Instance.Dispose();

        _boardSync.IsOffline = true;
        _boardSync.RaiseChanged();

        // Assert
        await _notifier.DidNotReceive().NotifyAsync(Arg.Any<string>(), Arg.Any<Severity>());
    }

    [Fact]
    public async Task LocalOnly_SuppressesOfflineAndSyncProblemAlerts()
    {
        var session = Substitute.For<IClientSessionProvider>();
        session.IsLoggedIn.Returns(true);
        session.IsLocalOnly.Returns(true);
        _ctx.Services.AddSingleton(session);
        _settingsService.Settings = new NotificationSettings { SyncFailureAlertsEnabled = true };
        var cut = _ctx.Render<GlobalSyncAlertHost>();

        _boardSync.IsOffline = true;
        await cut.InvokeAsync(_boardSync.RaiseChanged);

        _boardSync.IsOffline = false;
        _boardSync.SyncProblemMessage = "boom";
        await cut.InvokeAsync(_boardSync.RaiseChanged);

        await _notifier.DidNotReceive().NotifyAsync(Arg.Any<string>(), Arg.Any<Severity>());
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

        public event EventHandler? Changed;

        public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
    }

    private sealed class TestNotificationSettingsService : INotificationSettingsService
    {
        public NotificationSettings Settings { get; set; } = new();

        public Task<NotificationSettings> GetAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(Settings);

        public Task SaveAsync(NotificationSettings settings, CancellationToken cancellationToken = default)
        {
            Settings = settings;
            return Task.CompletedTask;
        }

#pragma warning disable CS0067
        public event EventHandler? Changed;
#pragma warning restore CS0067
    }
}
