namespace App.Shared.RCL.Models;

/// <summary>
/// Human-readable relative labels for to-do due dates.
/// </summary>
public static class TodoDueRelativeText
{
    public static string Format(DateOnly dueDate, DateOnly today)
    {
        var days = dueDate.DayNumber - today.DayNumber;

        if (days < 0)
        {
            return FormatOverdue(-days);
        }

        if (days == 0)
        {
            return Loc.Common["Due today"];
        }

        if (days == 1)
        {
            return Loc.Common["Due tomorrow"];
        }

        return FormatFuture(days);
    }

    private static string FormatOverdue(int days) =>
        days == 1 ? Loc.Common["1 day overdue"] : Loc.Common["{0} days overdue", days];

    private static string FormatFuture(int days)
    {
        if (days <= 30)
        {
            return Loc.Common["{0} days left", days];
        }

        var months = days / 30;
        return months == 1 ? Loc.Common["1 month left"] : Loc.Common["{0} months left", months];
    }
}
