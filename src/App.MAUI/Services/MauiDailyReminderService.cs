using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;

using Microsoft.Extensions.Logging;

using Plugin.LocalNotification;
using Plugin.LocalNotification.Core.Models;
using Plugin.LocalNotification.EventArgs;

namespace App.MAUI.Services;

/// <summary>
///     Schedules a one-shot local notification for the next daily reminder time, with content derived from
///     the current board. Reschedules when settings change or the app is foregrounded so the message stays
///     up to date.
/// </summary>
public sealed partial class MauiDailyReminderService : IDisposable
{
    private const int NotificationId = 42_001;

    public const string AndroidChannelId = "habitinator.daily";
    private readonly LocalFirstBoardDataService _board;
    private readonly ILogger<MauiDailyReminderService> _logger;

    private readonly INotificationSettingsService _notificationSettings;
    private readonly IUserDateFormatService _dateFormatService;
    private readonly IUserTimeZoneService _timeZoneService;
    private readonly IUserPreferencesService _preferencesService;
    private readonly IClock _clock;
    private readonly RemoteBoardRefreshService? _remoteRefresh;
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private readonly Lock _lastActionGate = new();
    private string? _lastActionKey;
    private DateTimeOffset _lastActionAt;
    private bool _launchActionChecked;
    private int _syncRequested;
    private int _syncLoopRunning;

    public MauiDailyReminderService(
        INotificationSettingsService notificationSettings,
        IUserDateFormatService dateFormatService,
        LocalFirstBoardDataService board,
        IUserTimeZoneService timeZoneService,
        IUserPreferencesService preferencesService,
        IClock clock,
        ILogger<MauiDailyReminderService> logger,
        RemoteBoardRefreshService? remoteRefresh = null)
    {
        _notificationSettings = notificationSettings;
        _dateFormatService = dateFormatService;
        _board = board;
        _timeZoneService = timeZoneService;
        _preferencesService = preferencesService;
        _clock = clock;
        _logger = logger;
        _remoteRefresh = remoteRefresh;
        _notificationSettings.Changed += OnSettingsChanged;
        _board.Mutated += OnBoardMutated;
        _remoteRefresh?.RegisterForRemoteRefresh(OnRemoteRefreshedAsync);
        LocalNotificationCenter.Current.NotificationActionTapped += OnNotificationActionTapped;
    }

    private Task OnRemoteRefreshedAsync()
    {
        // Remote pull already updated the local mirror before this runs. Rescheduling here
        // replaces the stale notification content with what the server shows.
        return SynchronizeAsync();
    }

    private void OnBoardMutated(object? sender, EventArgs e) => RequestSynchronize();

    private void OnSettingsChanged(object? sender, EventArgs e) => RequestSynchronize();

    private void OnNotificationActionTapped(NotificationActionEventArgs e)
    {
        if (!DailyReminderActionIds.IsReminderAction(e.ActionId))
        {
            return;
        }

        _ = HandleActionAsync(e.ActionId, e.Request);
    }

    /// <summary>
    ///     A cold start delivers the action through <see cref="LocalNotificationCenter.LaunchNotificationDetails" />,
    ///     because the action can arrive before this service subscribes. Read it once per process and
    ///     let the event path handle later taps.
    /// </summary>
    private async Task ProcessLaunchActionAsync()
    {
        if (_launchActionChecked)
        {
            return;
        }

        _launchActionChecked = true;
        var launch = LocalNotificationCenter.LaunchNotificationDetails;
        if (launch is { DidNotificationLaunchApp: true, ActionId: { } actionId, Request: { } request })
        {
            await HandleActionAsync(actionId, request).ConfigureAwait(false);
        }
    }

    private async Task HandleActionAsync(int actionId, NotificationRequest request)
    {
        if (!DailyReminderActionIds.IsReminderAction(actionId))
        {
            return;
        }

        var key = $"{actionId}:{request.NotificationId}:{request.ReturningData}";
        if (!ShouldHandleAction(key))
        {
            return;
        }

        try
        {
            var outcome = await DailyReminderActionHandler
                .ApplyAsync(actionId, request.ReturningData, _board)
                .ConfigureAwait(false);
            if (outcome is DailyReminderActionOutcome.Invalid or DailyReminderActionOutcome.NoLongerApplies)
            {
                _logger.LogInformation(
                    "Daily reminder action {ActionId} did not apply: {Outcome}.",
                    actionId,
                    outcome);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to apply daily reminder action {ActionId}.", actionId);
        }
    }

    /// <summary>
    ///     A cold start can reach both the event and the launch details for the same tap. The key
    ///     window drops the duplicate without blocking a later tap on the same notification.
    /// </summary>
    private bool ShouldHandleAction(string key)
    {
        var now = _clock.UtcNow;
        lock (_lastActionGate)
        {
            if (string.Equals(_lastActionKey, key, StringComparison.Ordinal)
                && now - _lastActionAt < TimeSpan.FromSeconds(30))
            {
                return false;
            }

            _lastActionKey = key;
            _lastActionAt = now;
            return true;
        }
    }

    /// <summary>
    ///     Coalesces bursts of board mutations into one reschedule. A bulk
    ///     move or delete used to queue one full reschedule per item.
    /// </summary>
    private void RequestSynchronize()
    {
        Interlocked.Exchange(ref _syncRequested, 1);
        StartSyncLoopIfIdle();
    }

    private void StartSyncLoopIfIdle()
    {
        if (Interlocked.CompareExchange(ref _syncLoopRunning, 1, 0) != 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                do
                {
                    Interlocked.Exchange(ref _syncRequested, 0);
                    await Task.Delay(200).ConfigureAwait(false);
                    await SynchronizeAsync().ConfigureAwait(false);
                }
                while (Interlocked.CompareExchange(ref _syncRequested, 0, 0) == 1);
            }
            catch (Exception ex)
            {
                _logger.LogTrace(ex, "Failed to reschedule daily reminder.");
            }
            finally
            {
                Interlocked.Exchange(ref _syncLoopRunning, 0);
                if (Volatile.Read(ref _syncRequested) == 1)
                {
                    StartSyncLoopIfIdle();
                }
            }
        });
    }

    public async Task SynchronizeAsync(CancellationToken cancellationToken = default)
    {
        if (!LocalNotificationCenter.Current.IsSupported)
        {
            return;
        }

        await _syncGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ProcessLaunchActionAsync().ConfigureAwait(false);

            var center = LocalNotificationCenter.Current;
            center.Cancel(NotificationId);

            var settings = await _notificationSettings.GetAsync(cancellationToken);
            if (!settings.DailyReminderEnabled || !settings.DailyReminderTime.HasValue)
            {
                return;
            }

            await _dateFormatService.InitializeAsync(cancellationToken).ConfigureAwait(false);

            var utcNow = _clock.UtcNow;
            var timeOfDay = DailyReminderSchedule.NormalizeTime(settings.DailyReminderTime);
            var next = DailyReminderSchedule.NextLocalTime(timeOfDay, utcNow, _timeZoneService, settings);

            TimeSpan? dayStart = null;
            try
            {
                var prefs = await _preferencesService.GetAsync(cancellationToken).ConfigureAwait(false);
                dayStart = prefs.DayStartLocalTime;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not load day-start for reminder content; using midnight.");
            }

            var snapshot = await _board.GetSnapshotAsync(cancellationToken);
            // Use the same calendar the board uses. The notification then lists what the app shows.
            var localToday = DailyReminderSchedule.ResolveToday(utcNow, _timeZoneService, dayStart);
            var plan = DailyReminderText.BuildPlan(snapshot, localToday, _dateFormatService.DateFormat);

            var perm = new NotificationPermission { AskPermission = true };
            if (!await center.AreNotificationsEnabled(perm).ConfigureAwait(false)
                && (!await center.RequestNotificationPermission(perm).ConfigureAwait(false)
                    || !await center.AreNotificationsEnabled(perm).ConfigureAwait(false)))
            {
                _logger.LogDebug("Daily reminder not scheduled: notification permission denied.");
                return;
            }

            var request = new NotificationRequest
            {
                NotificationId = NotificationId,
                Title = plan.Title,
                Subtitle = "Daily reminder",
                Description = plan.Body,
                CategoryType = plan.CanAct
                    ? NotificationCategoryType.Reminder
                    : NotificationCategoryType.None,
                ReturningData = plan.Action is null ? string.Empty : SharedJson.Serialize(plan.Action),
                Silent = !settings.SoundEnabledForDeviceNotifications,
                Android =
                {
                    ChannelId = AndroidChannelId
                },
                Schedule =
                {
                    NotifyTime = next,
                    RepeatType = NotificationRepeat.Daily
                }
            };

            await center.Show(request).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to update daily reminder notification.");
        }
        finally
        {
            _syncGate.Release();
        }
    }

    /// <summary>Next <paramref name="timeOfDay" /> on the device clock, today if still ahead, else tomorrow.</summary>
    internal static DateTime NextLocalNotificationTime(TimeSpan timeOfDay)
    {
        return DailyReminderSchedule.NextLocalTime(timeOfDay, DateTimeOffset.UtcNow, tz: null, settings: null);
    }

    public void Dispose()
    {
        _notificationSettings.Changed -= OnSettingsChanged;
        _board.Mutated -= OnBoardMutated;
        _remoteRefresh?.UnregisterForRemoteRefresh(OnRemoteRefreshedAsync);
        LocalNotificationCenter.Current.NotificationActionTapped -= OnNotificationActionTapped;

        _syncGate.Dispose();
    }
}
