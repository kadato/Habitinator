using App.Shared.RCL.Models;

namespace App.Web.Data;

public sealed class BoardItemEntity
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public ApplicationUser? User { get; set; }

    public BoardSection Section { get; set; }

    public string Title { get; set; } = string.Empty;

    public string? Notes { get; set; }

    public string? Tags { get; set; }

    public bool TrackPlus { get; set; } = true;

    public bool TrackMinus { get; set; } = true;

    public int ResetPeriod { get; set; }

    /// <summary>UTC date, the time is ignored, marking the local period the habit counters belong to.</summary>
    public DateTime? HabitPeriodStart { get; set; }

    public bool IsCompleted { get; set; }

    public int Counter { get; set; }

    public int NegativeCounter { get; set; }

    /// <summary>Optional habit goal for the current reset period. Null or zero means no goal.</summary>
    public int? TargetCount { get; set; }

    /// <summary>Weekday mask for habit due days, see <c>HabitSchedule</c>. Zero means every day.</summary>
    public int HabitWeekdays { get; set; }

    /// <summary>UTC date, the time is ignored, for daily scheduling.</summary>
    public DateTime? DailyStartDate { get; set; }

    public int DailyRepeatType { get; set; }

    public int DailyRepeatInterval { get; set; } = 1;

    /// <summary>Weekly weekday mask, see <c>DailyWeekdays</c>. Zero means no mask, legacy same-weekday.</summary>
    public int DailyWeekdays { get; set; }

    public string? ChecklistJson { get; set; }

    public DateTime? DailyLastCompletedOn { get; set; }

    /// <summary>
    /// UTC date a postponed daily occurrence now falls on. The occurrence is not due on the
    /// days it was moved from.
    /// </summary>
    public DateTime? DailyPostponedUntil { get; set; }

    /// <summary>
    /// UTC date the postponed occurrence was originally scheduled for. Null means the day
    /// before <see cref="DailyPostponedUntil" />.
    /// </summary>
    public DateTime? DailyPostponedFrom { get; set; }

    /// <summary>UTC date a daily occurrence was skipped. The day is not due but bridges the streak.</summary>
    public DateTime? DailySkippedOn { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }

    /// <summary>User-defined sort position within a section. New items get max+1. Drag-and-drop sets midpoint between neighbours.</summary>
    public double SortOrder { get; set; }

    /// <summary>When set, the row is a tombstone, soft-deleted. Live board queries exclude these.</summary>
    public DateTimeOffset? DeletedAtUtc { get; set; }

    /// <summary>True if the item is archived and hidden from the active board.</summary>
    public bool IsArchived { get; set; }
}
