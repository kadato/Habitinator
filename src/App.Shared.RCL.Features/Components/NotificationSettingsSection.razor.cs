#pragma warning disable S4487, S2325 // Flagged fields are read by the Razor markup part and flagged methods use services injected there; Sonar sees this code-behind file in isolation.
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

using MudBlazor;

namespace App.Shared.RCL.Components;

public partial class NotificationSettingsSection : IDisposable
{
    [Parameter]
    public bool ShowTitle { get; set; } = true;

    /// <summary>
    ///     True on hosts that can schedule a device notification. The web app cannot,
    ///     so it hides the daily reminder instead of showing a control that does nothing.
    /// </summary>
    [Parameter]
    public bool DeviceRemindersSupported { get; set; } = true;

    private NotificationSettings? _model;
    private TimeSpan? _dailyReminderTime;
    private TimeSpan? _quietStart;
    private TimeSpan? _quietEnd;
    private bool _loading = true;
    private string? _loadError;

    private async Task RequestBrowserNotificationsAsync()
    {
        try
        {
            await JS.InvokeVoidAsync("habitinatorLoadScript", "_content/App.Shared.RCL/js/focusTimerAlert.js");
            var granted = await JS.InvokeAsync<bool>("habitinatorRequestNotificationPermission");
            await Notifier.NotifyAsync(
                granted
                    ? Loc.Settings["Browser notifications are on."]
                    : Loc.Settings["Browser notifications are blocked. Allow them in your browser site settings."],
                granted ? Severity.Success : Severity.Warning);
        }
        catch (Exception)
        {
            await Notifier.NotifyAsync(Loc.Settings["Couldn't request browser notifications."], Severity.Warning);
        }
    }

    protected override async Task OnInitializedAsync()
    {
        RemoteBoardRefresh.RegisterForRemoteRefresh(HandleRemoteSettingsRefreshedAsync);
        try
        {
            var loaded = await NotificationSettingsService.GetAsync();
            ApplyModel(loaded);
        }
        catch (Exception ex)
        {
            _loadError = ex.Message;
            try { await Notifier.NotifyAsync(Loc.Settings["Could not load notification settings. Please try again."], Severity.Error); } catch (Exception) { /* Best-effort toast. Fallback UI already indicates the failure. */ }
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task RetryLoadAsync()
    {
        _loading = true;
        _loadError = null;
        StateHasChanged();
        try
        {
            var loaded = await NotificationSettingsService.GetAsync();
            ApplyModel(loaded);
        }
        catch (Exception ex)
        {
            _loadError = ex.Message;
            try { await Notifier.NotifyAsync(Loc.Settings["Could not load notification settings. Please try again."], Severity.Error); } catch (Exception) { /* Best-effort toast. Fallback UI already indicates the failure. */ }
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>Marshals hub-pushed refreshes onto the Blazor dispatcher.</summary>
    private Task HandleRemoteSettingsRefreshedAsync()
    {
        return InvokeAsync(OnRemoteSettingsRefreshedAsync);
    }

    private async Task OnRemoteSettingsRefreshedAsync()
    {
        try
        {
            var loaded = await NotificationSettingsService.GetAsync();
            ApplyModel(loaded);
            _loadError = null;
        }
        catch (Exception ex)
        {
            _loadError = ex.Message;
            try { await Notifier.NotifyAsync(Loc.Settings["Could not refresh notification settings."], Severity.Error); } catch (Exception) { /* Best-effort toast. Fallback already rendered. */ }
        }

        await InvokeAsync(StateHasChanged);
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing)
        {
            return;
        }

        RemoteBoardRefresh.UnregisterForRemoteRefresh(HandleRemoteSettingsRefreshedAsync);
    }

    private void ApplyModel(NotificationSettings s)
    {
        _model = Clone(s);
        _dailyReminderTime = s.DailyReminderTime ?? TimeSpan.FromHours(7);

        // Convert UTC times to local for display
        _quietStart = s.QuietHoursStartUtc.HasValue
            ? TimeZoneService.ConvertUtcTimeToLocal(s.QuietHoursStartUtc.Value)
            : TimeSpan.FromHours(22);
        _quietEnd = s.QuietHoursEndUtc.HasValue
            ? TimeZoneService.ConvertUtcTimeToLocal(s.QuietHoursEndUtc.Value)
            : TimeSpan.FromHours(7);
    }

    private static NotificationSettings Clone(NotificationSettings s)
    {
        return NotificationSettingsJson.DeserializeOrDefault(NotificationSettingsJson.Serialize(s));
    }

    private Task OnInAppChanged(bool v)
    {
        return SetAndSaveAsync(m => m.InAppMessagesEnabled = v);
    }

    private Task OnShowSuccessToastsChanged(bool v)
    {
        return SetAndSaveAsync(m => m.ShowSuccessToasts = v);
    }

    private Task OnShowWarningToastsChanged(bool v)
    {
        return SetAndSaveAsync(m => m.ShowWarningToasts = v);
    }

    private Task OnShowErrorToastsChanged(bool v)
    {
        return SetAndSaveAsync(m => m.ShowErrorToasts = v);
    }

    private Task OnToastDurationChanged(NotificationToastDuration v)
    {
        return SetAndSaveAsync(m => m.ToastDuration = v);
    }

    private Task OnDailyReminderEnabledChanged(bool v)
    {
        return SetAndSaveAsync(m => m.DailyReminderEnabled = v);
    }

    private Task OnDailyReminderTimeChanged(TimeSpan? t)
    {
        if (_model is null)
        {
            return Task.CompletedTask;
        }

        _dailyReminderTime = t;
        return SetAndSaveAsync(m => m.DailyReminderTime = t);
    }

    private Task OnQuietHoursEnabledChanged(bool v)
    {
        return SetAndSaveAsync(m => m.QuietHoursEnabled = v);
    }

    private Task OnFocusTimerAlertsEnabledChanged(bool v)
    {
        return SetAndSaveAsync(m => m.FocusTimerAlertsEnabled = v);
    }

    private Task OnSyncFailureAlertsEnabledChanged(bool v)
    {
        return SetAndSaveAsync(m => m.SyncFailureAlertsEnabled = v);
    }

    private Task OnSoundEnabledForDeviceNotificationsChanged(bool v)
    {
        return SetAndSaveAsync(m => m.SoundEnabledForDeviceNotifications = v);
    }

    private Task OnQuietStartChanged(TimeSpan? t)
    {
        if (_model is null)
        {
            return Task.CompletedTask;
        }

        _quietStart = t;
        // Convert local time to UTC for storage
        return SetAndSaveAsync(m => m.QuietHoursStartUtc = t.HasValue
            ? TimeZoneService.ConvertLocalTimeToUtc(t.Value)
            : null);
    }

    private Task OnQuietEndChanged(TimeSpan? t)
    {
        if (_model is null)
        {
            return Task.CompletedTask;
        }

        _quietEnd = t;
        // Convert local time to UTC for storage
        return SetAndSaveAsync(m => m.QuietHoursEndUtc = t.HasValue
            ? TimeZoneService.ConvertLocalTimeToUtc(t.Value)
            : null);
    }

    private Task SetAndSaveAsync(Action<NotificationSettings> mutate)
    {
        if (_model is null)
        {
            return Task.CompletedTask;
        }

        mutate(_model);
        return AutoSaveAsync();
    }

    private async Task AutoSaveAsync()
    {
        if (_model is null)
        {
            return;
        }

        try
        {
            SyncTimePickersToModel();
            await NotificationSettingsService.SaveAsync(_model);
        }
        catch (Exception ex)
        {
            await Notifier.NotifyAsync(Loc.Settings["Couldn't save settings: {0}", ex.Message], Severity.Error);
        }
    }

    private void SyncTimePickersToModel()
    {
        if (_model is null)
        {
            return;
        }

        _model.DailyReminderTime = _model.DailyReminderEnabled ? _dailyReminderTime : null;
        if (_model.QuietHoursEnabled)
        {
            // Convert local times to UTC for storage
            _model.QuietHoursStartUtc = _quietStart.HasValue
                ? TimeZoneService.ConvertLocalTimeToUtc(_quietStart.Value)
                : null;
            _model.QuietHoursEndUtc = _quietEnd.HasValue
                ? TimeZoneService.ConvertLocalTimeToUtc(_quietEnd.Value)
                : null;
        }
        else
        {
            _model.QuietHoursStartUtc = null;
            _model.QuietHoursEndUtc = null;
        }
    }

    private string GetTimeZoneDisplay()
    {
        if (!TimeZoneService.IsDetected)
        {
            return "UTC";
        }

        return TimeZoneService.TimeZoneId ?? TimeZoneService.GetTimeZoneAbbreviation();
    }


}
