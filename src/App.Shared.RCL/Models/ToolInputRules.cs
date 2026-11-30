using System.Globalization;

namespace App.Shared.RCL.Models;

/// <summary>
///     Input limits and parsers shared by the in-app assistant and the MCP server. Both surfaces
///     must accept the same section names, dates, and weekday forms, so validation lives here
///     instead of in each tool handler.
/// </summary>
public static class ToolInputRules
{
    public const int MaxTitleLength = 200;
    public const int MaxNotesLength = 4000;
    public const int MaxTagsLength = BoardTagUtil.MaxTagsLength;
    public const int MaxChecklistLength = 8000;
    public const int MaxCustomLabelLength = 500;

    public static bool TryParseItemId(string? value, out Guid itemId) =>
        Guid.TryParse(value, out itemId);

    public static bool TryParseSection(string? value, out BoardSection section)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "habit":
                section = BoardSection.Habit;
                return true;
            case "daily":
                section = BoardSection.Daily;
                return true;
            case "todo":
                section = BoardSection.Todo;
                return true;
            default:
                section = default;
                return false;
        }
    }

    public static bool TryParseIsoDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(
            value?.Trim(),
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);

    /// <summary>Accepts a full or three-letter day name, or Sunday = 0 through Saturday = 6.</summary>
    public static bool TryParseDayOfWeek(string? value, out DayOfWeek day)
    {
        day = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
        {
            if (number is < 0 or > 6)
            {
                return false;
            }

            day = (DayOfWeek)number;
            return true;
        }

        if (Enum.TryParse(trimmed, ignoreCase: true, out day))
        {
            return true;
        }

        day = trimmed.ToUpperInvariant() switch
        {
            "SUN" => DayOfWeek.Sunday,
            "MON" => DayOfWeek.Monday,
            "TUE" => DayOfWeek.Tuesday,
            "WED" => DayOfWeek.Wednesday,
            "THU" => DayOfWeek.Thursday,
            "FRI" => DayOfWeek.Friday,
            "SAT" => DayOfWeek.Saturday,
            _ => (DayOfWeek)(-1)
        };
        return (int)day >= 0;
    }

    /// <summary>
    ///     Parses a weekday schedule spec: a mask from 0 to 127, <c>weekdays</c>, <c>weekends</c>,
    ///     <c>all</c>/<c>everyday</c>, or a list of day names such as <c>Mon,Wed,Fri</c>.
    /// </summary>
    public static bool TryParseWeekdaySpec(string? value, out int mask)
    {
        mask = DailyWeekdays.None;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric))
        {
            if (numeric is < DailyWeekdays.None or > DailyWeekdays.All)
            {
                return false;
            }

            mask = numeric;
            return true;
        }

        switch (trimmed.ToLowerInvariant())
        {
            case "weekdays":
                mask = DailyWeekdays.From(
                    DayOfWeek.Monday,
                    DayOfWeek.Tuesday,
                    DayOfWeek.Wednesday,
                    DayOfWeek.Thursday,
                    DayOfWeek.Friday);
                return true;
            case "weekends":
                mask = DailyWeekdays.From(DayOfWeek.Saturday, DayOfWeek.Sunday);
                return true;
            case "all":
            case "everyday":
            case "every day":
                mask = DailyWeekdays.All;
                return true;
        }

        var parts = trimmed.Split(
            [',', ';', '|', ' '],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        var parsed = DailyWeekdays.None;
        foreach (var part in parts)
        {
            if (!TryParseDayOfWeek(part, out var day))
            {
                return false;
            }

            parsed |= 1 << (int)day;
        }

        mask = DailyWeekdays.Normalize(parsed);
        return true;
    }

    /// <summary>Parses a list of day names, numbers, or abbreviations into a weekday mask.</summary>
    public static bool TryParseWeekdayNames(IEnumerable<string>? names, out int mask, out string? invalidName)
    {
        mask = DailyWeekdays.None;
        invalidName = null;
        if (names is null)
        {
            return false;
        }

        var any = false;
        var parsed = DailyWeekdays.None;
        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            if (!TryParseDayOfWeek(name, out var day))
            {
                invalidName = name.Trim();
                return false;
            }

            parsed |= 1 << (int)day;
            any = true;
        }

        if (!any)
        {
            return false;
        }

        mask = DailyWeekdays.Normalize(parsed);
        return true;
    }
}
