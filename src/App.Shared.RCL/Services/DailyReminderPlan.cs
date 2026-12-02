namespace App.Shared.RCL.Services;

/// <summary>Action identifiers shared by the reminder scheduler and the action handler.</summary>
public static class DailyReminderActionIds
{
    public const int Complete = 1;

    public const int Skip = 2;

    public static bool IsReminderAction(int actionId) => actionId is Complete or Skip;
}

/// <summary>
///     Identifies the daily and the day a notification action applies to. The reminder stores this
///     in the notification's returning data, so a tap after midnight still applies to the day the
///     reminder was built for.
/// </summary>
public sealed record DailyReminderActionPayload(Guid ItemId, DateOnly Date);

/// <summary>
///     The text and optional single-item action target for the daily reminder. Actions are offered
///     only when exactly one daily is due, so the Done and Skip labels have one meaning.
/// </summary>
public sealed record DailyReminderPlan(string Title, string Body, DailyReminderActionPayload? Action)
{
    public bool CanAct => Action is not null;
}

/// <summary>
///     One notification for a single due daily. The title names the daily, so its Done and Skip
///     buttons have one meaning even when several dailies are due at the same time.
/// </summary>
public sealed record DailyReminderActionPlan(string Title, string Body, DailyReminderActionPayload Action);

/// <summary>
///     Every notification to schedule for one day. The digest carries the day summary. A day with
///     one due daily keeps the action on the digest. A day with several due dailies moves the
///     actions to one notification per daily and leaves the digest as the group summary.
/// </summary>
public sealed record DailyReminderPlanSet(DailyReminderPlan Digest, IReadOnlyList<DailyReminderActionPlan> Actions)
{
    /// <summary>True when the actions moved off the digest and each daily needs its own notification.</summary>
    public bool HasPerDailyNotifications => Actions.Count > 0;
}
