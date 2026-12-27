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

public sealed class NotificationSettingsSectionTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly INotificationSettingsService _settingsService = Substitute.For<INotificationSettingsService>();
    private readonly IRemoteBoardRefreshService _remoteBoardRefresh = Substitute.For<IRemoteBoardRefreshService>();
    private readonly IUserNotifier _notifier = Substitute.For<IUserNotifier>();
    private readonly IUserTimeZoneService _timeZoneService = Substitute.For<IUserTimeZoneService>();

    public NotificationSettingsSectionTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddSingleton<INotificationSettingsService>(_settingsService);
        _ctx.Services.AddSingleton<IRemoteBoardRefreshService>(_remoteBoardRefresh);
        _ctx.Services.AddSingleton<IUserNotifier>(_notifier);
        _ctx.Services.AddSingleton<IUserTimeZoneService>(_timeZoneService);

        // Render PopoverProvider to satisfy MudBlazor dropdowns/pickers/switches
        _ctx.Render<MudPopoverProvider>();

        _timeZoneService.IsDetected.Returns(true);
        _timeZoneService.TimeZoneId.Returns("America/New_York");
        _timeZoneService.ConvertUtcTimeToLocal(Arg.Any<TimeSpan>()).Returns(x => x.Arg<TimeSpan>());
        _timeZoneService.ConvertLocalTimeToUtc(Arg.Any<TimeSpan>()).Returns(x => x.Arg<TimeSpan>());
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public void Renders_LoadingSkeletons_Initially()
    {
        var tcs = new TaskCompletionSource<NotificationSettings>();
        _settingsService.GetAsync(Arg.Any<CancellationToken>()).Returns(tcs.Task);

        var cut = _ctx.Render<NotificationSettingsSection>();

        cut.FindComponents<MudSkeleton>().Should().NotBeEmpty();
    }

    [Fact]
    public void Renders_Settings_OnceLoaded()
    {
        var settings = new NotificationSettings
        {
            InAppMessagesEnabled = true,
            ShowSuccessToasts = true,
            ShowWarningToasts = false,
            ShowErrorToasts = true,
            ToastDuration = NotificationToastDuration.Long,
            DailyReminderEnabled = true,
            DailyReminderTime = TimeSpan.FromHours(8),
            FocusTimerAlertsEnabled = true,
            SyncFailureAlertsEnabled = false,
            SoundEnabledForDeviceNotifications = true,
            QuietHoursEnabled = true,
            QuietHoursStartUtc = TimeSpan.FromHours(22),
            QuietHoursEndUtc = TimeSpan.FromHours(6)
        };
        _settingsService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(settings));

        var cut = _ctx.Render<NotificationSettingsSection>();

        var switches = cut.FindComponents<MudSwitch<bool>>();
        switches.Should().HaveCount(9);
        switches[0].Instance.Value.Should().BeTrue(); // In-app
        switches[1].Instance.Value.Should().BeTrue(); // Success
        switches[2].Instance.Value.Should().BeFalse(); // Warning
        switches[3].Instance.Value.Should().BeTrue(); // Error
        switches[4].Instance.Value.Should().BeTrue(); // Daily
        switches[5].Instance.Value.Should().BeTrue(); // Focus
        switches[6].Instance.Value.Should().BeFalse(); // Sync
        switches[7].Instance.Value.Should().BeTrue(); // Sound
        switches[8].Instance.Value.Should().BeTrue(); // Quiet

        var select = cut.FindComponent<MudSelect<NotificationToastDuration>>();
        select.Instance.Value.Should().Be(NotificationToastDuration.Long);

        var timePickers = cut.FindComponents<MudTimePicker>();
        timePickers.Should().HaveCount(3);
        timePickers[0].Instance.Time.Should().Be(TimeSpan.FromHours(8)); // Daily reminder time
        timePickers[1].Instance.Time.Should().Be(TimeSpan.FromHours(22)); // Quiet start
        timePickers[2].Instance.Time.Should().Be(TimeSpan.FromHours(6)); // Quiet end
    }

    [Fact]
    public void Disables_SubToastsAndDuration_WhenInAppDisabled()
    {
        var settings = new NotificationSettings
        {
            InAppMessagesEnabled = false
        };
        _settingsService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(settings));

        var cut = _ctx.Render<NotificationSettingsSection>();

        var switches = cut.FindComponents<MudSwitch<bool>>();
        switches[1].Instance.Disabled.Should().BeTrue(); // Success toast switch
        switches[2].Instance.Disabled.Should().BeTrue(); // Warning toast switch
        switches[3].Instance.Disabled.Should().BeTrue(); // Error toast switch

        var select = cut.FindComponent<MudSelect<NotificationToastDuration>>();
        select.Instance.Disabled.Should().BeTrue();
    }

    [Fact]
    public async Task AutoSaves_ToggleInAppMessages()
    {
        var settings = new NotificationSettings
        {
            InAppMessagesEnabled = true
        };
        _settingsService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(settings));

        var cut = _ctx.Render<NotificationSettingsSection>();
        var switches = cut.FindComponents<MudSwitch<bool>>();

        await cut.InvokeAsync(() => switches[0].Instance.ValueChanged.InvokeAsync(false));

        await _settingsService.Received().SaveAsync(Arg.Is<NotificationSettings>(s => s != null && !s.InAppMessagesEnabled));
    }

    [Fact]
    public async Task AutoSaves_DailyReminderTime_AndDisabling()
    {
        var settings = new NotificationSettings
        {
            DailyReminderEnabled = true,
            DailyReminderTime = TimeSpan.FromHours(7)
        };
        _settingsService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(settings));

        var cut = _ctx.Render<NotificationSettingsSection>();
        var timePickers = cut.FindComponents<MudTimePicker>();

        await cut.InvokeAsync(() => timePickers[0].Instance.TimeChanged.InvokeAsync(TimeSpan.FromHours(9)));

        await _settingsService.Received().SaveAsync(Arg.Is<NotificationSettings>(s => s != null && s.DailyReminderTime == TimeSpan.FromHours(9)));

        _settingsService.ClearReceivedCalls();
        var switches = cut.FindComponents<MudSwitch<bool>>();
        await cut.InvokeAsync(() => switches[4].Instance.ValueChanged.InvokeAsync(false));

        await _settingsService.Received().SaveAsync(Arg.Is<NotificationSettings>(s => s != null && !s.DailyReminderEnabled && s.DailyReminderTime == null));
    }

    [Fact]
    public async Task AutoSaves_QuietHours_WithTimeZoneConversion()
    {
        var settings = new NotificationSettings
        {
            QuietHoursEnabled = true,
            QuietHoursStartUtc = TimeSpan.FromHours(22),
            QuietHoursEndUtc = TimeSpan.FromHours(6)
        };
        _settingsService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(settings));

        // Mock local-to-UTC conversion: shift start by 4 hours, plus 4 hours.
        _timeZoneService.ConvertLocalTimeToUtc(TimeSpan.FromHours(18)).Returns(TimeSpan.FromHours(22));
        _timeZoneService.ConvertLocalTimeToUtc(TimeSpan.FromHours(2)).Returns(TimeSpan.FromHours(6));

        var cut = _ctx.Render<NotificationSettingsSection>();
        var timePickers = cut.FindComponents<MudTimePicker>();

        await cut.InvokeAsync(() => timePickers[1].Instance.TimeChanged.InvokeAsync(TimeSpan.FromHours(18)));

        await _settingsService.Received().SaveAsync(Arg.Is<NotificationSettings>(s => s != null && s.QuietHoursStartUtc == TimeSpan.FromHours(22)));
    }

    [Fact]
    public void Displays_ErrorAlert_OnLoadException()
    {
        _settingsService.GetAsync(Arg.Any<CancellationToken>()).Returns(x => Task.FromException<NotificationSettings>(new InvalidOperationException("Database error")));

        var cut = _ctx.Render<NotificationSettingsSection>();

        cut.Markup.Should().Contain("Notifications unavailable");
        cut.FindComponents<MudAlert>().Should().BeEmpty("inline alert is replaced by toast + minimal fallback");
        cut.Markup.Should().Contain("Retry");
    }

    [Fact]
    public async Task RemoteRefresh_Refetches_NotificationSettings()
    {
        var settings = new NotificationSettings { InAppMessagesEnabled = true };
        _settingsService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(settings));

        Func<Task>? refreshCallback = null;
        _remoteBoardRefresh.When(x => x.RegisterForRemoteRefresh(Arg.Any<Func<Task>>()))
            .Do(callInfo => refreshCallback = callInfo.Arg<Func<Task>>());

        var cut = _ctx.Render<NotificationSettingsSection>();
        refreshCallback.Should().NotBeNull();

        var refreshedSettings = new NotificationSettings { InAppMessagesEnabled = false };
        _settingsService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(refreshedSettings));

        await cut.InvokeAsync(async () => await refreshCallback());

        var switches = cut.FindComponents<MudSwitch<bool>>();
        switches[0].Instance.Value.Should().BeFalse();
    }
}
