namespace App.Shared.RCL.Services;

/// <summary>
///     Gives every reminder action a stable notification id inside the scheduler's fixed range. The
///     id comes from the daily's id instead of its position in the list, so completing one daily
///     does not move the other reminders. A delivered reminder then stays in the shade across a
///     reschedule, because the next plan asks for the same id with the same action payload.
/// </summary>
public static class DailyReminderNotificationIds
{
    /// <summary>The first id the scheduler uses for one daily's own notification.</summary>
    public const int FirstActionId = 42_100;

    /// <summary>The number of per-daily notifications a day can carry.</summary>
    public const int MaxActionNotifications = 20;

    /// <summary>
    ///     Returns one id per action, in the order of <paramref name="actions" />. Only the first
    ///     <see cref="MaxActionNotifications" /> actions get an id. Two dailies that land in the
    ///     same slot are probed into the next free one.
    /// </summary>
    public static IReadOnlyList<int> Assign(IReadOnlyList<DailyReminderActionPlan> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);

        var count = Math.Min(actions.Count, MaxActionNotifications);
        var used = new bool[MaxActionNotifications];
        var ids = new int[count];
        for (var i = 0; i < count; i++)
        {
            var slot = (int)(Hash(actions[i].Action.ItemId) % MaxActionNotifications);
            while (used[slot])
            {
                slot = (slot + 1) % MaxActionNotifications;
            }

            used[slot] = true;
            ids[i] = FirstActionId + slot;
        }

        return ids;
    }

    /// <summary>True when the id belongs to the daily reminder: the digest or one daily's own notification.</summary>
    public static bool IsReminderId(int notificationId, int digestNotificationId) =>
        notificationId == digestNotificationId
        || (notificationId >= FirstActionId && notificationId < FirstActionId + MaxActionNotifications);

    /// <summary>FNV-1a over the 16 bytes, so the slot is the same across processes and app versions.</summary>
    private static uint Hash(Guid id)
    {
        Span<byte> bytes = stackalloc byte[16];
        id.TryWriteBytes(bytes);
        var hash = 2166136261u;
        foreach (var b in bytes)
        {
            hash ^= b;
            hash *= 16777619u;
        }

        return hash;
    }
}
