using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services;

/// <summary>
/// Validates an export file before restore. Strings, enums, sections, duplicates,
/// and sizes fail the file. Numbers the server already clamps on write are left
/// for the import service to clamp the same way.
/// </summary>
public static class UserDataImportValidator
{
    public const int MaxItems = 2000;
    public const int MaxEvents = 50000;

    /// <returns>First problem found, or null when the file restores cleanly.</returns>
    public static string? Validate(UserDataExportDto? data)
    {
        if (data is null)
        {
            return Loc.System["The file is empty or is not a Habitinator export."];
        }

        if (data.Items is null)
        {
            return Loc.System["The file has no items list. Export again from Settings."];
        }

        if (data.Items.Count > MaxItems)
        {
            return Loc.System["The file holds {0} items, above the {1} limit.", data.Items.Count, MaxItems];
        }

        if (data.Events is null)
        {
            return Loc.System["The file has no activity list. Export again from Settings."];
        }

        if (data.Events.Count > MaxEvents)
        {
            return Loc.System["The file holds {0} activity events, above the {1} limit.", data.Events.Count, MaxEvents];
        }

        var ids = new HashSet<Guid>();
        for (var i = 0; i < data.Items.Count; i++)
        {
            var entry = data.Items[i];
            if (entry?.Item is null)
            {
                return Loc.System["Item {0} is missing data. Export again from Settings.", i + 1];
            }

            if (!ids.Add(entry.Item.Id))
            {
                return Loc.System["Item {0} reuses an id already in the file.", i + 1];
            }

            if (ValidateItem(entry, i) is { } itemError)
            {
                return itemError;
            }
        }

        for (var i = 0; i < data.Events.Count; i++)
        {
            if (ValidateEvent(data.Events[i], i) is { } eventError)
            {
                return eventError;
            }
        }

        return null;
    }

    private static string? ValidateItem(BoardSyncItem entry, int index)
    {
        var n = index + 1;
        var item = entry.Item;
        if (!Enum.IsDefined(entry.Section))
        {
            return Loc.System["Item {0} has an unknown section.", n];
        }

        if (entry.Section != item.Section)
        {
            return Loc.System["Item {0} says it is a {1} but holds {2} data.", n, entry.Section, item.Section];
        }

        var title = item.Title?.Trim();
        if (string.IsNullOrEmpty(title))
        {
            return Loc.System["Item {0} has no title.", n];
        }

        if (title.Length > 200)
        {
            return Loc.System["Item {0} has a title above the 200 character limit.", n];
        }

        if (item.Notes is { Length: > 4000 })
        {
            return Loc.System["Item {0} has notes above the 4000 character limit.", n];
        }

        if (item.Tags is { Length: > 500 })
        {
            return Loc.System["Item {0} has tags above the 500 character limit.", n];
        }

        if (item.ChecklistJson is { Length: > 8000 })
        {
            return Loc.System["Item {0} has a checklist above the 8000 character limit.", n];
        }

        if (item is DailyItem daily && !Enum.IsDefined(daily.DailyRepeat))
        {
            return Loc.System["Item {0} has an unknown repeat type.", n];
        }

        if (item is HabitItem habit && !Enum.IsDefined(habit.ResetPeriod))
        {
            return Loc.System["Item {0} has an unknown reset period.", n];
        }

        return null;
    }

    private static string? ValidateEvent(UserActivityEventRecord record, int index)
    {
        var n = index + 1;
        if (!Enum.IsDefined(record.EventType))
        {
            return Loc.System["Activity {0} has an unknown event type.", n];
        }

        if (record.OccurredAtUtc == default)
        {
            return Loc.System["Activity {0} has no timestamp.", n];
        }

        if (record.DurationSeconds is < 0)
        {
            return Loc.System["Activity {0} has a negative duration.", n];
        }

        return null;
    }
}
