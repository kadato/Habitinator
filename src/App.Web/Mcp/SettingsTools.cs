using System.ComponentModel;
using System.Text.Json;

using App.Shared.RCL.Models;
using App.Web.Data;
using App.Web.Tooling;

using Microsoft.EntityFrameworkCore;

using ModelContextProtocol.Server;

namespace App.Web.Mcp;

[McpServerToolType]
public sealed class SettingsTools(IDbContextFactory<ApplicationDbContext> dbFactory, IHttpContextAccessor http)
{
    [McpServerTool(Name = BoardToolCatalog.Names.GetPreferences, Title = "Get preferences", ReadOnly = true, OpenWorld = false, Destructive = false)]
    [Description("Reads user preferences: date format, day start, timezone override, display name, theme, pomodoro setup, keyboard shortcuts.")]
    public async Task<UserPreferences> GetPreferences(CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        return row?.UserPreferences ?? UserPreferences.CreateDefault();
    }

    [McpServerTool(Name = BoardToolCatalog.Names.PutPreferences, Title = "Update preferences", Idempotent = true, OpenWorld = true, Destructive = false)]
    [Description("Updates user preferences field by field. Omit a field to keep its value. For a full replace use set_preferences_json.")]
    public async Task<UserPreferences> PutPreferences( // NOSONAR: MCP tool parameters form the public tool schema.
        [Description("Date format or null to keep.")] string? dateFormat = null,
        [Description("Day start as HH:mm or null to keep.")] string? dayStartLocalTime = null,
        [Description("Timezone override id or null to keep. Empty string clears it.")] string? timeZoneOverrideId = null,
        [Description("Display name or null to keep. Empty string clears it.")] string? displayName = null,
        [Description("Theme: System, Light, or Dark, or null to keep.")] AppTheme? theme = null,
        [Description("Pomodoro work minutes 1 to 180, or null to keep.")] int? pomodoroWorkMinutes = null,
        [Description("Pomodoro short break 1 to 60, or null to keep.")] int? pomodoroShortBreakMinutes = null,
        [Description("Pomodoro long break 1 to 120, or null to keep.")] int? pomodoroLongBreakMinutes = null,
        [Description("Pomodoro cycles before long break 1 to 12, or null to keep.")] int? pomodoroCyclesBeforeLongBreak = null,
        [Description("Keyboard shortcuts on or off, or null to keep.")] bool? enableKeyboardShortcuts = null,
        CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        McpInput.CheckDateFormat(dateFormat);
        McpInput.CheckDisplayName(displayName);
        McpInput.CheckTimeZoneOverride(timeZoneOverrideId);
        McpInput.CheckPomodoro("Pomodoro work minutes", pomodoroWorkMinutes, 1, 180);
        McpInput.CheckPomodoro("Pomodoro short break minutes", pomodoroShortBreakMinutes, 1, 60);
        McpInput.CheckPomodoro("Pomodoro long break minutes", pomodoroLongBreakMinutes, 1, 120);
        McpInput.CheckPomodoro("Pomodoro cycles before long break", pomodoroCyclesBeforeLongBreak, 1, 12);
        TimeSpan? dayStart = null;
        if (dayStartLocalTime is not null)
        {
            dayStart = McpInput.ParseTimeOfDay(dayStartLocalTime, "Day start");
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw McpUser.MissingAccount();

        var prefs = row.UserPreferences ?? UserPreferences.CreateDefault();
        if (dateFormat is not null)
        {
            prefs.DateFormat = dateFormat;
        }

        if (dayStart.HasValue)
        {
            prefs.DayStartLocalTime = dayStart.Value;
        }

        if (timeZoneOverrideId is not null)
        {
            prefs.TimeZoneOverrideId = timeZoneOverrideId.Length == 0 ? null : timeZoneOverrideId;
        }

        if (displayName is not null)
        {
            prefs.DisplayName = displayName.Length == 0 ? null : displayName;
        }

        if (theme.HasValue)
        {
            prefs.Theme = theme.Value;
        }

        if (pomodoroWorkMinutes.HasValue)
        {
            prefs.PomodoroWorkDurationMinutes = pomodoroWorkMinutes.Value;
        }

        if (pomodoroShortBreakMinutes.HasValue)
        {
            prefs.PomodoroShortBreakMinutes = pomodoroShortBreakMinutes.Value;
        }

        if (pomodoroLongBreakMinutes.HasValue)
        {
            prefs.PomodoroLongBreakMinutes = pomodoroLongBreakMinutes.Value;
        }

        if (pomodoroCyclesBeforeLongBreak.HasValue)
        {
            prefs.PomodoroCyclesBeforeLongBreak = pomodoroCyclesBeforeLongBreak.Value;
        }

        if (enableKeyboardShortcuts.HasValue)
        {
            prefs.EnableKeyboardShortcuts = enableKeyboardShortcuts.Value;
        }

        row.UserPreferences = prefs.Normalize();
        db.Entry(row).Property(r => r.UserPreferences).IsModified = true;
        await db.SaveChangesAsync(cancellationToken);
        return row.UserPreferences;
    }

    [McpServerTool(Name = BoardToolCatalog.Names.SetPreferencesJson, Title = "Replace preferences", Idempotent = true, OpenWorld = true, Destructive = false)]
    [Description("Replaces all user preferences with a JSON document. Read get_preferences first and keep every field you do not mean to change.")]
    public async Task<UserPreferences> SetPreferencesJson(
        [Description("Full preferences JSON document.")] string json,
        CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        UserPreferences? prefs;
        try
        {
            prefs = JsonSerializer.Deserialize<UserPreferences>(json, App.Shared.RCL.Services.JsonDefaults.Api);
        }
        catch (JsonException)
        {
            throw new McpFieldException("json",
                $"expected a preferences document as produced by get_preferences, got {McpInput.PreviewReceived(json)}.");
        }

        if (prefs is null)
        {
            throw new McpFieldException("json",
                $"expected a preferences document as produced by get_preferences, got {McpInput.PreviewReceived(json)}.");
        }

        McpInput.CheckDateFormat(prefs.DateFormat);
        McpInput.CheckDisplayName(prefs.DisplayName);
        McpInput.CheckTimeZoneOverride(prefs.TimeZoneOverrideId);
        McpInput.CheckPomodoro("Pomodoro work minutes", prefs.PomodoroWorkDurationMinutes, 1, 180);
        McpInput.CheckPomodoro("Pomodoro short break minutes", prefs.PomodoroShortBreakMinutes, 1, 60);
        McpInput.CheckPomodoro("Pomodoro long break minutes", prefs.PomodoroLongBreakMinutes, 1, 120);
        McpInput.CheckPomodoro("Pomodoro cycles before long break", prefs.PomodoroCyclesBeforeLongBreak, 1, 12);

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw McpUser.MissingAccount();
        row.UserPreferences = prefs.Normalize();
        await db.SaveChangesAsync(cancellationToken);
        return row.UserPreferences;
    }

    [McpServerTool(Name = BoardToolCatalog.Names.GetNotificationSettings, Title = "Get notification settings", ReadOnly = true, OpenWorld = false, Destructive = false)]
    [Description("Reads notification settings: toasts, daily reminder, focus timer and sync alerts, sound, quiet hours.")]
    public async Task<NotificationSettings> GetNotificationSettings(CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        return row?.NotificationSettings ?? NotificationSettings.CreateDefault();
    }

    [McpServerTool(Name = BoardToolCatalog.Names.PutNotificationSettings, Title = "Update notification settings", Idempotent = true, OpenWorld = true, Destructive = false)]
    [Description("Updates notification settings field by field. Omit a field to keep its value. For a full replace use set_notification_settings_json.")]
    public async Task<NotificationSettings> PutNotificationSettings( // NOSONAR: MCP tool parameters form the public tool schema.
        [Description("In-app messages on or off, or null to keep.")] bool? inAppMessagesEnabled = null,
        [Description("Success toasts on or off, or null to keep.")] bool? showSuccessToasts = null,
        [Description("Warning toasts on or off, or null to keep.")] bool? showWarningToasts = null,
        [Description("Error toasts on or off, or null to keep.")] bool? showErrorToasts = null,
        [Description("Toast duration: Short, Normal, or Long, or null to keep.")] NotificationToastDuration? toastDuration = null,
        [Description("Daily reminder on or off, or null to keep.")] bool? dailyReminderEnabled = null,
        [Description("Daily reminder as HH:mm or null to keep.")] string? dailyReminderTime = null,
        [Description("Focus timer alerts on or off, or null to keep.")] bool? focusTimerAlertsEnabled = null,
        [Description("Sync failure alerts on or off, or null to keep.")] bool? syncFailureAlertsEnabled = null,
        [Description("Sound for device notifications on or off, or null to keep.")] bool? soundEnabled = null,
        [Description("Quiet hours on or off, or null to keep.")] bool? quietHoursEnabled = null,
        [Description("Quiet window start as HH:mm UTC, or null to keep.")] string? quietHoursStartUtc = null,
        [Description("Quiet window end as HH:mm UTC, or null to keep.")] string? quietHoursEndUtc = null,
        CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        var reminder = ParseOptionalTime(dailyReminderTime, "Daily reminder time");
        var quietStart = ParseOptionalTime(quietHoursStartUtc, "Quiet hours start");
        var quietEnd = ParseOptionalTime(quietHoursEndUtc, "Quiet hours end");

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw McpUser.MissingAccount();

        var settings = row.NotificationSettings ?? NotificationSettings.CreateDefault();
        ApplyToastSettings(settings, inAppMessagesEnabled, showSuccessToasts, showWarningToasts, showErrorToasts, toastDuration);
        ApplyReminderSettings(settings, dailyReminderEnabled, reminder, focusTimerAlertsEnabled, syncFailureAlertsEnabled);
        ApplyQuietHoursSettings(settings, soundEnabled, quietHoursEnabled, quietStart, quietEnd);

        row.NotificationSettings = settings;
        db.Entry(row).Property(r => r.NotificationSettings).IsModified = true;
        await db.SaveChangesAsync(cancellationToken);
        return settings;
    }

    private static TimeSpan? ParseOptionalTime(string? value, string label) =>
        value is null ? null : McpInput.ParseTimeOfDay(value, label);

    private static void ApplyToastSettings(
        NotificationSettings settings,
        bool? inAppMessagesEnabled,
        bool? showSuccessToasts,
        bool? showWarningToasts,
        bool? showErrorToasts,
        NotificationToastDuration? toastDuration)
    {
        if (inAppMessagesEnabled.HasValue)
        {
            settings.InAppMessagesEnabled = inAppMessagesEnabled.Value;
        }

        if (showSuccessToasts.HasValue)
        {
            settings.ShowSuccessToasts = showSuccessToasts.Value;
        }

        if (showWarningToasts.HasValue)
        {
            settings.ShowWarningToasts = showWarningToasts.Value;
        }

        if (showErrorToasts.HasValue)
        {
            settings.ShowErrorToasts = showErrorToasts.Value;
        }

        if (toastDuration.HasValue)
        {
            settings.ToastDuration = toastDuration.Value;
        }
    }

    private static void ApplyReminderSettings(
        NotificationSettings settings,
        bool? dailyReminderEnabled,
        TimeSpan? dailyReminderTime,
        bool? focusTimerAlertsEnabled,
        bool? syncFailureAlertsEnabled)
    {
        if (dailyReminderEnabled.HasValue)
        {
            settings.DailyReminderEnabled = dailyReminderEnabled.Value;
        }

        if (dailyReminderTime.HasValue)
        {
            settings.DailyReminderTime = dailyReminderTime;
        }

        if (focusTimerAlertsEnabled.HasValue)
        {
            settings.FocusTimerAlertsEnabled = focusTimerAlertsEnabled.Value;
        }

        if (syncFailureAlertsEnabled.HasValue)
        {
            settings.SyncFailureAlertsEnabled = syncFailureAlertsEnabled.Value;
        }
    }

    private static void ApplyQuietHoursSettings(
        NotificationSettings settings,
        bool? soundEnabled,
        bool? quietHoursEnabled,
        TimeSpan? quietHoursStartUtc,
        TimeSpan? quietHoursEndUtc)
    {
        if (soundEnabled.HasValue)
        {
            settings.SoundEnabledForDeviceNotifications = soundEnabled.Value;
        }

        if (quietHoursEnabled.HasValue)
        {
            settings.QuietHoursEnabled = quietHoursEnabled.Value;
        }

        if (quietHoursStartUtc.HasValue)
        {
            settings.QuietHoursStartUtc = quietHoursStartUtc;
        }

        if (quietHoursEndUtc.HasValue)
        {
            settings.QuietHoursEndUtc = quietHoursEndUtc;
        }
    }

    [McpServerTool(Name = BoardToolCatalog.Names.SetNotificationSettingsJson, Title = "Replace notification settings", Idempotent = true, OpenWorld = true, Destructive = false)]
    [Description("Replaces all notification settings with a JSON document. Read get_notification_settings first and keep every field you do not mean to change.")]
    public async Task<NotificationSettings> SetNotificationSettingsJson(
        [Description("Full notification settings JSON document.")] string json,
        CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        NotificationSettings? settings;
        try
        {
            settings = JsonSerializer.Deserialize<NotificationSettings>(json, App.Shared.RCL.Services.JsonDefaults.Api);
        }
        catch (JsonException)
        {
            throw new McpFieldException("json",
                $"expected a notification settings document as produced by get_notification_settings, got {McpInput.PreviewReceived(json)}.");
        }

        if (settings is null)
        {
            throw new McpFieldException("json",
                $"expected a notification settings document as produced by get_notification_settings, got {McpInput.PreviewReceived(json)}.");
        }

        CheckNotificationTimes(settings);

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw McpUser.MissingAccount();
        row.NotificationSettings = settings;
        await db.SaveChangesAsync(cancellationToken);
        return settings;
    }

    private static void CheckNotificationTimes(NotificationSettings settings)
    {
        CheckOptionalTimeOfDay(settings.DailyReminderTime, "Daily reminder time");
        CheckOptionalTimeOfDay(settings.QuietHoursStartUtc, "Quiet hours start");
        CheckOptionalTimeOfDay(settings.QuietHoursEndUtc, "Quiet hours end");
    }

    private static void CheckOptionalTimeOfDay(TimeSpan? value, string name)
    {
        if (value.HasValue && (value.Value < TimeSpan.Zero || value.Value >= TimeSpan.FromDays(1)))
        {
            var field = name.Replace(" ", "", StringComparison.Ordinal);
            field = string.IsNullOrEmpty(field) ? "value" : char.ToLowerInvariant(field[0]) + field[1..];
            throw new McpFieldException(field,
                $"expected HH:mm within one day, got '{value.Value}'.");
        }
    }
}
