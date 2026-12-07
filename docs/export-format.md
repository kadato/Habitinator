# Export format

The export bundle is a single ZIP file. The JSON file inside is the complete backup and the only file the app can import. The CSV files are flat tables for spreadsheets and other apps.

Field names are stable, dates are ISO-8601, ids are GUIDs, and nothing is encrypted or tied to the app.

## Where to find it

Find the export in **Settings > Export your data**:

- **Export data** downloads the JSON backup.
- **Export CSV + JSON** downloads the ZIP bundle.

Both work offline. An offline export reads the local mirror and includes changes the outbox has not sent yet. The local activity log keeps about 400 days, so an offline export may hold less activity history than an online export. The server export is the long-range source.

## ZIP layout

| File | Purpose |
| --- | --- |
| `habitinator-export.json` | Complete backup. Import this in **Settings > Import data**. |
| `board.csv` | One row per habit, daily, and to-do. |
| `checklist.csv` | One row per checklist item, joined to the board row by `ItemId`. |
| `activity.csv` | One row per activity event. |
| `ai-chat.json` | Optional. AI assistant chat history stored on this device. It is not part of the JSON backup and is not imported. |
| `conflicts.json` | Optional. Sync conflicts where a device version lost. The losing versions are kept for reference and are not imported. |
| `README.txt` | A short readme, generated with the export. |

CSV files are UTF-8 with a byte order mark. Rows end with CRLF. Values containing a comma, quote, or line break are quoted, and quotes are doubled.

## JSON

The JSON file is UTF-8, indented, and PascalCase. The `FormatVersion` field records the schema version. The current version is `BoardProtocolVersion.Current`.

The AI assistant chat history is not in the JSON. It lives only on the device, so the browser or app writes it directly into `ai-chat.json` when it is present. It is readable for transfer, but the import only restores the JSON backup.

```json
{
  "ExportedAtUtc": "2026-12-06T10:00:00+00:00",
  "Items": [
    {
      "Section": "Habit",
      "Item": {
        "Id": "0f6c7d1e-6a0e-4b8e-9f2a-1d3c5e7a9b0c",
        "Title": "Read",
        "Counter": 3
      }
    }
  ],
  "Events": [
    {
      "OccurredAtUtc": "2026-12-06T09:30:00+00:00",
      "EventType": "HabitPlus",
      "BoardItemId": "0f6c7d1e-6a0e-4b8e-9f2a-1d3c5e7a9b0c"
    }
  ],
  "Preferences": null,
  "NotificationSettings": null,
  "ExportedForLocalDay": "2026-12-06",
  "FormatVersion": 1
}
```

Top-level fields:

| Field | Meaning |
| --- | --- |
| `ExportedAtUtc` | The time the app built the export. |
| `Items` | Active and archived board items. Each entry carries `Section` and `Item`. |
| `Events` | Activity events, oldest first. |
| `Preferences` | User preferences, when available. The export masks the AI API key because it is write-only. |
| `NotificationSettings` | Reminder settings, when available. |
| `ExportedForLocalDay` | Your local day at export time. |
| `FormatVersion` | The export schema version. The app does not silently downgrade a newer version. |

Item fields are flat inside `Item` and depend on `Section`:

- All sections: `Id`, `Title`, `Notes`, `Tags`, `Priority`, `ChecklistJson`, `IsArchived`, `SortOrder`, `CreatedAtUtc`, `ServerUpdatedAtUtc`.
- Habit: `Counter`, `NegativeCounter`, `TargetCount`, `TrackPlus`, `TrackMinus`, `ResetPeriod`, `HabitPeriodStart`, `HabitWeekdays`.
- Daily: `IsCompleted`, `Counter`, `DailyStartDate`, `DailyRepeat`, `DailyRepeatInterval`, `DailyWeekdays`, `DailyLastCompletedOn`, `DailyPostponedUntil`, `DailyPostponedFrom`, `DailySkippedOn`.
- To-do: `IsCompleted`, `TodoDueDate`, `TodoRepeat`, `TodoRepeatInterval`, `TodoRepeatAnchorDay`, `TodoRepeatEndDate`, `TodoLastCompletedOn`.

`ChecklistJson` is an array of `{ Id, Text, IsDone, DoneOn }`. Use `checklist.csv` if you do not want to parse it.

## CSV columns

`board.csv`:

`Section,Id,Title,Notes,Tags,Priority,IsArchived,SortOrder,ChecklistJson,CreatedAtUtc,ServerUpdatedAtUtc,IsCompleted,Counter,NegativeCounter,TargetCount,TrackPlus,TrackMinus,ResetPeriod,HabitPeriodStart,HabitWeekdays,DailyStartDate,DailyRepeat,DailyRepeatInterval,DailyWeekdays,DailyLastCompletedOn,DailyPostponedUntil,DailyPostponedFrom,DailySkippedOn,TodoDueDate,TodoRepeat,TodoRepeatInterval,TodoRepeatAnchorDay,TodoRepeatEndDate,TodoLastCompletedOn`

Empty cells mean the field does not apply to that section. Booleans are `true` and `false`. Sort order is the stored double used for manual ordering. It is an implementation detail, not a stable user-facing rank.

`checklist.csv`:

`ItemId,ItemTitle,Section,RowId,Text,IsDone,DoneOn`

`activity.csv`:

`OccurredAtUtc,EventType,BoardItemId,DurationSeconds,CustomLabel`

## Import

The import accepts only the JSON backup. Importing replaces your board, activity events, preferences, and notification settings. It is not a merge.

The import validator rejects unknown sections, missing ids or titles, duplicate ids, oversized strings, more than 2,000 items, and more than 50,000 activity events. Import a file from a newer `FormatVersion` with a newer app version.

The app saves an offline import locally and retries it when it reconnects.

## Versioning

`BoardProtocolVersion.Current` is the single version for the board API, the local mirror, and the export. `src/App.Shared.RCL/Models/BoardProtocolVersion.cs` defines it. A format change that older clients cannot read must increase the version.

The format contains no app-specific database ids, no encryption keys, and no server-only fields. You can read it without Habitinator.
