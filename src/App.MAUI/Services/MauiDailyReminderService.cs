using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;

using Microsoft.Extensions.Logging;

using Plugin.LocalNotification;
using Plugin.LocalNotification.Core.Models;
using Plugin.LocalNotification.EventArgs;

namespace App.MAUI.Services;

/// <summary>
///     Schedules the repeating daily reminder from the current board. One alarm carries the digest:
///     a day with one due daily keeps Done and Skip on it, and a day with several lets the digest's
///     receiver post one grouped notification per daily. Reschedules when settings change or the app
///     is foregrounded so the content stays up to date.
/// </summary>
public sealed partial class MauiDailyReminderService : IDisposable
{
    private const int DigestNotificationId = 42_001;

    private const string NotificationGroup = "habitinator.daily";

    private static readonly int[] ReminderNotificationIds =
    [
        DigestNotificationId,
        .. Enumerable.Range(
            DailyReminderNotificationIds.FirstActionId,
            DailyReminderNotificationIds.MaxActionNotifications)
    ];

    public const string AndroidChannelId = "habitinator.daily";

    /// <summary>
    ///     How late a reminder may arrive before it is dropped. The plugin's one-minute default is
    ///     shorter than the window Android gives an inexact alarm, so a batched alarm could skip the
    ///     whole day. Half an hour keeps a late nudge useful without showing one from the night before.
    /// </summary>
    internal static readonly TimeSpan ReminderAllowedDelay = TimeSpan.FromMinutes(30);
    private readonly LocalFirstBoardDataService _board;
    private readonly ILogger<MauiDailyReminderService> _logger;

    private readonly INotificationSettingsService _notificationSettings;
    private readonly IUserDateFormatService _dateFormatService;
    private readonly IUserTimeZoneService _timeZoneService;
    private readonly IUserPreferencesService _preferencesService;
    private readonly IApiSession _session;
    private readonly IInitialBoardLoadGate _initialLoad;
    private readonly IClock _clock;
    private readonly RemoteBoardRefreshService? _remoteRefresh;
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Lock _lastActionGate = new();
    private string? _lastActionKey;
    private DateTimeOffset _lastActionAt;
    private bool _launchActionChecked;
    private volatile bool _disposed;
    private int _syncRequested;
    private int _syncLoopRunning;
    private int _publishingChildren;

    public MauiDailyReminderService( // NOSONAR: DI constructor. The container resolves each dependency, and a wrapper type would only hide the registrations.
        INotificationSettingsService notificationSettings,
        IUserDateFormatService dateFormatService,
        LocalFirstBoardDataService board,
        IUserTimeZoneService timeZoneService,
        IUserPreferencesService preferencesService,
        IApiSession session,
        IInitialBoardLoadGate initialLoad,
        IClock clock,
        ILogger<MauiDailyReminderService> logger,
        RemoteBoardRefreshService? remoteRefresh = null)
    {
        _notificationSettings = notificationSettings;
        _dateFormatService = dateFormatService;
        _board = board;
        _timeZoneService = timeZoneService;
        _preferencesService = preferencesService;
        _session = session;
        _initialLoad = initialLoad;
        _clock = clock;
        _logger = logger;
        _remoteRefresh = remoteRefresh;
        _notificationSettings.Changed += OnSettingsChanged;
        _board.Mutated += OnBoardMutated;
        _remoteRefresh?.RegisterForRemoteRefresh(OnRemoteRefreshedAsync);
    }

    private Task OnRemoteRefreshedAsync()
    {
        // Remote pull already updated the local mirror before this runs. Rescheduling here
        // replaces the stale notification content with what the server shows.
        return SynchronizeAsync(CancellationToken.None);
    }

    private void OnBoardMutated(object? sender, EventArgs e) => RequestSynchronize();

    private void OnSettingsChanged(object? sender, EventArgs e) => RequestSynchronize();

    /// <summary>
    ///     A cold start delivers the action through <see cref="LocalNotificationCenter.LaunchNotificationDetails" />,
    ///     because the action can arrive before this service exists. The composition root subscribes
    ///     to the tapped event before the first activity, so this only covers a missed event.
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
            await HandleActionAsync(actionId, request);
        }
    }

    /// <summary>The composition root forwards every reminder tap here, including one that arrives before this service exists.</summary>
    internal async Task HandleActionAsync(int actionId, NotificationRequest request)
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
            var today = await ResolveLocalTodayAsync(CancellationToken.None);
            var outcome = await DailyReminderActionHandler
                .ApplyAsync(actionId, request.ReturningData, today, _board, _disposeCts.Token);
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
        if (_disposed || Interlocked.CompareExchange(ref _syncLoopRunning, 1, 0) != 0)
        {
            return;
        }

        var token = _disposeCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                do
                {
                    Interlocked.Exchange(ref _syncRequested, 0);
                    await Task.Delay(200, token);
                    await SynchronizeAsync(token);
                }
                while (!_disposed && Interlocked.CompareExchange(ref _syncRequested, 0, 0) == 1);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Service is disposing.
            }
            catch (Exception ex)
            {
                _logger.LogTrace(ex, "Failed to reschedule daily reminder.");
            }
            finally
            {
                Interlocked.Exchange(ref _syncLoopRunning, 0);
                if (!_disposed && Volatile.Read(ref _syncRequested) == 1)
                {
                    StartSyncLoopIfIdle();
                }
            }
        }, CancellationToken.None);
    }

    public async Task SynchronizeAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || !LocalNotificationCenter.Current.IsSupported)
        {
            return;
        }

        try
        {
            await _syncGate.WaitAsync(cancellationToken);
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        try
        {
            await ProcessLaunchActionAsync();

            var center = LocalNotificationCenter.Current;

            // The stored session loads on the first page, after OnStart asks for a reschedule. The
            // default settings in that window carry the fallback 07:00 time, which would schedule the
            // wrong reminder until the user's settings arrive a moment later.
            if (!_session.IsReady)
            {
                return;
            }

            if (!_session.IsLoggedIn)
            {
                center.Cancel(ReminderNotificationIds);
                return;
            }

            // Rescheduling reads the whole board. Let the board's first read finish so the
            // reminder does not queue a second full read ahead of first paint.
            await _initialLoad.WaitForCompletionAsync(TimeSpan.FromSeconds(5), cancellationToken);

            var plan = await LoadReminderPlanAsync(cancellationToken);
            if (plan is null)
            {
                center.Cancel(ReminderNotificationIds);
                return;
            }

            var perm = new NotificationPermission { AskPermission = true };
            if (!await RunOnMainThreadAsync(() => center.AreNotificationsEnabled(perm))
                && (!await RunOnMainThreadAsync(() => center.RequestNotificationPermission(perm))
                    || !await RunOnMainThreadAsync(() => center.AreNotificationsEnabled(perm))))
            {
                _logger.LogDebug("Daily reminder not scheduled: notification permission denied.");
                return;
            }

            // One alarm carries the whole reminder. When several alarms fire in the same instant the
            // device delivers only some of the broadcasts, so only the digest is scheduled; its
            // receiver posts the per-daily notifications through PublishReminderChildrenAsync.
            var digest = CreateDigestNotification(plan);
            var children = CreateChildNotifications(plan);
            var planned = new List<(int Id, NotificationRequest Request)> { (DigestNotificationId, digest) };
            planned.AddRange(children);
            await CancelStaleAsync(center, planned);

            // Android hands an inexact alarm a delivery window. A reschedule inside that window,
            // which the minute settings poll can start, used to replace the pending alarm with
            // tomorrow's and drop today's reminder.
            if (!await IsDigestDueButNotPostedAsync(center))
            {
                await center.Show(digest);
            }

            // A board change or a late app open after the digest fired still gets the children.
            await PostMissingChildrenAsync(center, children);

            if (plan.PlanSet.Actions.Count > DailyReminderNotificationIds.MaxActionNotifications)
            {
                _logger.LogDebug(
                    "Daily reminder scheduled {Shown} of {Total} daily actions; the digest lists the rest.",
                    DailyReminderNotificationIds.MaxActionNotifications,
                    plan.PlanSet.Actions.Count);
            }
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

    /// <summary>
    ///     MAUI's permission APIs throw when called from a background thread. The sync loop and
    ///     board mutation handlers call this service from background tasks, so the permission
    ///     check must run on the main thread instead of failing every reschedule.
    /// </summary>
    private static Task<T> RunOnMainThreadAsync<T>(Func<Task<T>> action) =>
        Microsoft.Maui.ApplicationModel.MainThread.InvokeOnMainThreadAsync(action);

    /// <summary>
    ///     True when the digest alarm is already due but the plugin has not posted it yet. Android
    ///     alarms carry a delivery window, so replacing the request inside that window moves the
    ///     whole reminder to tomorrow.
    /// </summary>
    private async Task<bool> IsDigestDueButNotPostedAsync(INotificationService center)
    {
        try
        {
            var pending = await center.GetPendingNotificationList();
            var digest = pending.FirstOrDefault(request => request.NotificationId == DigestNotificationId);
            if (digest?.Schedule?.NotifyTime is not { } notifyTime)
            {
                return false;
            }

            var now = DateTime.Now;
            return notifyTime <= now && notifyTime >= now - ReminderAllowedDelay;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not read the pending reminders. Rescheduling the digest.");
            return false;
        }
    }

    /// <summary>The settings, board plan, and next alarm time for one reschedule.</summary>
    private sealed record ReminderPlan(
        NotificationSettings Settings,
        DailyReminderPlanSet PlanSet,
        DateOnly LocalToday,
        DateTime Next);

    /// <summary>
    ///     Reads the settings and the board and builds the day's reminder plan, or null when the
    ///     reminder is off.
    /// </summary>
    private async Task<ReminderPlan?> LoadReminderPlanAsync(CancellationToken cancellationToken)
    {
        var settings = await _notificationSettings.GetAsync(cancellationToken);
        if (!settings.DailyReminderEnabled || !settings.DailyReminderTime.HasValue)
        {
            return null;
        }
        await _dateFormatService.InitializeAsync(cancellationToken);

        var utcNow = _clock.UtcNow;
        var timeOfDay = DailyReminderSchedule.NormalizeTime(settings.DailyReminderTime);
        var next = DailyReminderSchedule.NextLocalTime(timeOfDay, utcNow, _timeZoneService, settings);

        var snapshot = await _board.GetSnapshotAsync(cancellationToken);
        // Use the same calendar the board uses. The notification then lists what the app shows.
        var localToday = await ResolveLocalTodayAsync(cancellationToken);
        var planSet = DailyReminderText.BuildPlanSet(snapshot, localToday, _dateFormatService.DateFormat);
        return new ReminderPlan(settings, planSet, localToday, next);
    }

    /// <summary>
    ///     The board's calendar day, shared by the plan and the action so a Done tap lands on the
    ///     occurrence the notification named.
    /// </summary>
    private async Task<DateOnly> ResolveLocalTodayAsync(CancellationToken cancellationToken)
    {
        TimeSpan? dayStart = null;
        try
        {
            var prefs = await _preferencesService.GetAsync(cancellationToken);
            dayStart = prefs.DayStartLocalTime;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not load day-start for the reminder. Using midnight.");
        }

        return DailyReminderSchedule.ResolveToday(_clock.UtcNow, _timeZoneService, dayStart);
    }

    /// <summary>
    ///     Posts the per-daily notifications when the digest is about to be shown. The digest is the
    ///     only scheduled reminder, so one receiver execution owns the whole group instead of racing
    ///     several alarms that the device may drop.
    /// </summary>
    internal async Task PublishReminderChildrenAsync(NotificationRequest digestRequest)
    {
        if (digestRequest.NotificationId != DigestNotificationId
            || Interlocked.Exchange(ref _publishingChildren, 1) != 0)
        {
            return;
        }

        try
        {
            var center = LocalNotificationCenter.Current;
            if (!_session.IsLoggedIn)
            {
                _logger.LogInformation("Daily reminder fan-out skipped: no signed-in session.");
                return;
            }

            var plan = await LoadReminderPlanAsync(CancellationToken.None);
            if (plan is null)
            {
                _logger.LogInformation("Daily reminder fan-out skipped: the reminder is disabled.");
                return;
            }

            var children = CreateChildNotifications(plan);
            _logger.LogInformation(
                "Daily reminder fan-out for {Today}: {Count} children from {Actions} due dailies.",
                plan.LocalToday,
                children.Count,
                plan.PlanSet.Actions.Count);
            if (children.Count == 0)
            {
                return;
            }

            var planned = new List<(int Id, NotificationRequest Request)> { (DigestNotificationId, digestRequest) };
            planned.AddRange(children);
            await CancelStaleAsync(center, planned);
            await PostChildrenAsync(center, children);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to post the per-daily reminder notifications.");
        }
        finally
        {
            Interlocked.Exchange(ref _publishingChildren, 0);
        }
    }

    /// <summary>
    ///     Posts every child when the digest fires. The fan-out owns the group at that moment, so a
    ///     child posted by an earlier run is refreshed rather than skipped.
    /// </summary>
    private static async Task PostChildrenAsync(
        INotificationService center,
        List<(int Id, NotificationRequest Request)> children)
    {
        foreach (var (_, request) in children)
        {
            await center.Show(request);
        }
    }

    /// <summary>
    ///     Posts the children a reschedule finds missing while the digest is still in the shade, and
    ///     leaves alone one the user dismissed: the delivered list keeps it, so a sync does not bring
    ///     it back.
    /// </summary>
    private static async Task PostMissingChildrenAsync(
        INotificationService center,
        List<(int Id, NotificationRequest Request)> children)
    {
        if (children.Count == 0)
        {
            return;
        }

        var activeIds = (await center.GetActiveNotifications())
            .Select(n => n.NotificationId)
            .ToHashSet();
        if (!activeIds.Contains(DigestNotificationId))
        {
            return;
        }

        var delivered = await center.GetDeliveredNotificationList();
        var deliveredData = delivered
            .GroupBy(r => r.NotificationId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(r => r.ReturningData ?? string.Empty).ToList());
        foreach (var (id, request) in children)
        {
            if (deliveredData.TryGetValue(id, out var data)
                && data.Contains(request.ReturningData ?? string.Empty))
            {
                continue;
            }

            await center.Show(request);
        }
    }

    /// <summary>
    ///     Builds the one scheduled notification. A day with several due dailies gets the digest as
    ///     the group summary; a day with one keeps the Done and Skip actions on the digest itself.
    /// </summary>
    private static NotificationRequest CreateDigestNotification(ReminderPlan plan) =>
        plan.PlanSet.HasPerDailyNotifications
            ? CreateNotification(
                DigestNotificationId,
                plan.PlanSet.Digest.Title,
                plan.PlanSet.Digest.Body,
                null,
                plan.Next,
                new NotificationDelivery(plan.Settings, NotificationGroup, IsGroupSummary: true))
            : CreateNotification(
                DigestNotificationId,
                plan.PlanSet.Digest.Title,
                plan.PlanSet.Digest.Body,
                plan.PlanSet.Digest.Action,
                plan.Next,
                new NotificationDelivery(plan.Settings, Group: null, IsGroupSummary: false));

    /// <summary>
    ///     Builds one notification per due daily. A per-daily id comes from the daily's id, not its
    ///     position, so the others keep their ids when one daily is completed. The requests carry no
    ///     schedule because the digest's receiver posts them right away.
    /// </summary>
    private static List<(int Id, NotificationRequest Request)> CreateChildNotifications(ReminderPlan plan)
    {
        if (!plan.PlanSet.HasPerDailyNotifications)
        {
            return [];
        }

        var actions = plan.PlanSet.Actions
            .Take(DailyReminderNotificationIds.MaxActionNotifications)
            .ToList();
        var ids = DailyReminderNotificationIds.Assign(actions);
        var children = new List<(int Id, NotificationRequest Request)>(actions.Count);
        for (var i = 0; i < actions.Count; i++)
        {
            children.Add((ids[i], CreateNotification(
                ids[i],
                actions[i].Title,
                actions[i].Body,
                actions[i].Action,
                next: null,
                new NotificationDelivery(plan.Settings, NotificationGroup, IsGroupSummary: false))));
        }

        return children;
    }

    /// <summary>
    ///     Cancels reminder ids the plan drops, hands to another daily, or still has scheduled as a
    ///     child. The digest is the only scheduled reminder now; a pending child is left over from an
    ///     older build or from before the single-alarm change, so its alarm goes away while the
    ///     delivered children that still match the plan stay in the shade.
    /// </summary>
    private async Task CancelStaleAsync(
        INotificationService center,
        IReadOnlyList<(int Id, NotificationRequest Request)> planned)
    {
        try
        {
            var wanted = planned.ToDictionary(
                p => p.Id,
                p => p.Request.ReturningData ?? string.Empty);
            foreach (var request in await center.GetPendingNotificationList())
            {
                if (!DailyReminderNotificationIds.IsReminderId(request.NotificationId, DigestNotificationId))
                {
                    continue;
                }

                var isStale = request.NotificationId != DigestNotificationId
                    || !wanted.TryGetValue(request.NotificationId, out var plannedData)
                    || !string.Equals(plannedData, request.ReturningData ?? string.Empty, StringComparison.Ordinal);
                if (isStale)
                {
                    center.Cancel(request.NotificationId);
                }
            }

            foreach (var request in await center.GetDeliveredNotificationList())
            {
                if (!DailyReminderNotificationIds.IsReminderId(request.NotificationId, DigestNotificationId))
                {
                    continue;
                }

                if (!wanted.TryGetValue(request.NotificationId, out var plannedData)
                    || !string.Equals(plannedData, request.ReturningData ?? string.Empty, StringComparison.Ordinal))
                {
                    center.Cancel(request.NotificationId);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Daily reminder ids could not be compared; keeping the scheduled notifications.");
        }
    }

    private sealed record NotificationDelivery(
        NotificationSettings Settings,
        string? Group,
        bool IsGroupSummary);

    /// <summary>
    ///     Builds one scheduled notification. The digest and the per-daily notifications share the
    ///     channel, sound, and group, so only the title, body, action, and group role differ. A null
    ///     <paramref name="next" /> posts the notification right away instead of scheduling it.
    /// </summary>
    private static NotificationRequest CreateNotification(
        int notificationId,
        string title,
        string body,
        DailyReminderActionPayload? action,
        DateTime? next,
        NotificationDelivery delivery)
    {
        var request = new NotificationRequest
        {
            NotificationId = notificationId,
            Title = title,
            Subtitle = Loc.System["Daily reminder"],
            Description = body,
            CategoryType = action is null
                ? NotificationCategoryType.None
                : NotificationCategoryType.Reminder,
            ReturningData = action is null ? string.Empty : SharedJson.Serialize(action),
            Silent = !delivery.Settings.SoundEnabledForDeviceNotifications,
            Android =
            {
                ChannelId = AndroidChannelId,
                IsGroupSummary = delivery.IsGroupSummary
            },
            Schedule =
            {
                NotifyTime = next,
                RepeatType = next.HasValue ? NotificationRepeat.Daily : NotificationRepeat.No,
                Android =
                {
                    // Android batches inexact alarms, which this app falls back to when it may not
                    // schedule exact ones, so the alarm can arrive minutes late. The plugin drops a
                    // notification whose NotifyTime is older than this delay, and its one-minute
                    // default threw away a reminder that arrived three minutes late on the Galaxy A71.
                    AllowedDelay = ReminderAllowedDelay
                }
            }
        };

        if (delivery.Group is not null)
        {
            request.Group = delivery.Group;
        }

        return request;
    }

    /// <summary>Next <paramref name="timeOfDay" /> on the device clock, today if still ahead, else tomorrow.</summary>
    internal static DateTime NextLocalNotificationTime(TimeSpan timeOfDay)
    {
        return DailyReminderSchedule.NextLocalTime(timeOfDay, DateTimeOffset.UtcNow, tz: null, settings: null);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _notificationSettings.Changed -= OnSettingsChanged;
        _board.Mutated -= OnBoardMutated;
        _remoteRefresh?.UnregisterForRemoteRefresh(OnRemoteRefreshedAsync);

        try
        {
            _disposeCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed.
        }

        if (_syncGate.Wait(TimeSpan.FromSeconds(1), CancellationToken.None))
        {
            _syncGate.Dispose();
        }

        _disposeCts.Dispose();
    }
}
