using App.Shared.RCL.Models;

namespace App.Shared.RCL.Components.Dialogs;

public static class EditDialogHelpers
{
    public static string FormatTags(string? rawTags)
    {
        return string.Join(",", BoardTagUtil.ParseTags(rawTags));
    }

    public static int CountTags(string? rawTags)
    {
        return string.IsNullOrWhiteSpace(rawTags)
            ? 0
            : FormatTags(rawTags).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;
    }

    public static string WeekdayShort(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => Loc.Dialogs["Mon"],
        DayOfWeek.Tuesday => Loc.Dialogs["Tue"],
        DayOfWeek.Wednesday => Loc.Dialogs["Wed"],
        DayOfWeek.Thursday => Loc.Dialogs["Thu"],
        DayOfWeek.Friday => Loc.Dialogs["Fri"],
        DayOfWeek.Saturday => Loc.Dialogs["Sat"],
        DayOfWeek.Sunday => Loc.Dialogs["Sun"],
        _ => day.ToString(),
    };

    public static string WeekdayFull(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => Loc.Dialogs["Monday"],
        DayOfWeek.Tuesday => Loc.Dialogs["Tuesday"],
        DayOfWeek.Wednesday => Loc.Dialogs["Wednesday"],
        DayOfWeek.Thursday => Loc.Dialogs["Thursday"],
        DayOfWeek.Friday => Loc.Dialogs["Friday"],
        DayOfWeek.Saturday => Loc.Dialogs["Saturday"],
        DayOfWeek.Sunday => Loc.Dialogs["Sunday"],
        _ => day.ToString(),
    };

    public static List<ChecklistRow> ParseChecklistRows(string? checklistJson)
    {
        return DailyChecklistJson.Parse(checklistJson)
            .Select(x => new ChecklistRow { Id = x.Id, Text = x.Text, IsDone = x.IsDone, DoneOn = x.DoneOn })
            .ToList();
    }

    public static string? SerializeChecklistRows(IReadOnlyList<ChecklistRow> rows)
    {
        return DailyChecklistJson.Serialize(ChecklistRow.ToChecklistModel(rows));
    }

    public static string? CleanStringPayload(string? input)
    {
        return string.IsNullOrWhiteSpace(input) ? null : input.Trim();
    }
}
