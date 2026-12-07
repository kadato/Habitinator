using System.Globalization;
using System.IO.Compression;
using System.Text;

using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services;

/// <summary>
///     Builds the portable export bundle: the JSON backup plus flat CSV tables for
///     board items, checklist rows, and activity events. The bundle is a ZIP so a
///     user can move the data into a spreadsheet or another app without parsing JSON.
/// </summary>
public static class UserDataExportBundle
{
    public const string JsonEntryName = "habitinator-export.json";
    public const string BoardEntryName = "board.csv";
    public const string ChecklistEntryName = "checklist.csv";
    public const string ActivityEntryName = "activity.csv";
    public const string ReadmeEntryName = "README.txt";
    public const string AiChatEntryName = "ai-chat.json";
    public const string ConflictsEntryName = "conflicts.json";

    private static readonly string[] BoardColumns =
    [
        "Section", "Id", "Title", "Notes", "Tags", "Priority", "IsArchived", "SortOrder",
        "ChecklistJson", "CreatedAtUtc", "ServerUpdatedAtUtc", "IsCompleted", "Counter",
        "NegativeCounter", "TargetCount", "TrackPlus", "TrackMinus", "ResetPeriod",
        "HabitPeriodStart", "HabitWeekdays", "DailyStartDate", "DailyRepeat",
        "DailyRepeatInterval", "DailyWeekdays", "DailyLastCompletedOn", "DailyPostponedUntil",
        "DailyPostponedFrom", "DailySkippedOn", "TodoDueDate", "TodoRepeat",
        "TodoRepeatInterval", "TodoRepeatAnchorDay", "TodoRepeatEndDate", "TodoLastCompletedOn"
    ];

    public static byte[] Build(
        UserDataExportDto data,
        string? aiChatJson = null,
        string? conflictsJson = null)
    {
        ArgumentNullException.ThrowIfNull(data);

        var hasAiChat = !string.IsNullOrWhiteSpace(aiChatJson);
        var hasConflicts = !string.IsNullOrWhiteSpace(conflictsJson);
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddTextEntry(zip, JsonEntryName, SharedExportJson.Serialize(data), bom: false);
            AddTextEntry(zip, BoardEntryName, BuildBoardCsv(data.Items), bom: true);
            AddTextEntry(zip, ChecklistEntryName, BuildChecklistCsv(data.Items), bom: true);
            AddTextEntry(zip, ActivityEntryName, BuildActivityCsv(data.Events), bom: true);
            if (hasAiChat)
            {
                AddTextEntry(zip, AiChatEntryName, aiChatJson!, bom: false);
            }

            if (hasConflicts)
            {
                AddTextEntry(zip, ConflictsEntryName, conflictsJson!, bom: false);
            }

            AddTextEntry(zip, ReadmeEntryName, BuildReadme(data, hasAiChat, hasConflicts), bom: false);
        }

        return buffer.ToArray();
    }

    private static string BuildBoardCsv(IReadOnlyList<BoardSyncItem> entries)
    {
        var csv = new StringBuilder();
        AppendCsvRow(csv, BoardColumns);

        foreach (var entry in entries)
        {
            var item = entry.Item;
            var values = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Section"] = entry.Section.ToString(),
                ["Id"] = item.Id.ToString("D", CultureInfo.InvariantCulture),
                ["Title"] = item.Title,
                ["Notes"] = item.Notes,
                ["Tags"] = item.Tags,
                ["Priority"] = item.Priority.ToString(),
                ["IsArchived"] = Format(item.IsArchived),
                ["SortOrder"] = Format(item.SortOrder),
                ["ChecklistJson"] = item.ChecklistJson,
                ["CreatedAtUtc"] = Format(item.CreatedAtUtc),
                ["ServerUpdatedAtUtc"] = Format(item.ServerUpdatedAtUtc)
            };

            switch (item)
            {
                case HabitItem habit:
                    values["Counter"] = Format(habit.Counter);
                    values["NegativeCounter"] = Format(habit.NegativeCounter);
                    values["TargetCount"] = Format(habit.TargetCount);
                    values["TrackPlus"] = Format(habit.TrackPlus);
                    values["TrackMinus"] = Format(habit.TrackMinus);
                    values["ResetPeriod"] = habit.ResetPeriod.ToString();
                    values["HabitPeriodStart"] = Format(habit.HabitPeriodStart);
                    values["HabitWeekdays"] = Format(habit.HabitWeekdays);
                    break;
                case DailyItem daily:
                    values["IsCompleted"] = Format(daily.IsCompleted);
                    values["Counter"] = Format(daily.Counter);
                    values["DailyStartDate"] = Format(daily.DailyStartDate);
                    values["DailyRepeat"] = daily.DailyRepeat.ToString();
                    values["DailyRepeatInterval"] = Format(daily.DailyRepeatInterval);
                    values["DailyWeekdays"] = Format(daily.DailyWeekdays);
                    values["DailyLastCompletedOn"] = Format(daily.DailyLastCompletedOn);
                    values["DailyPostponedUntil"] = Format(daily.DailyPostponedUntil);
                    values["DailyPostponedFrom"] = Format(daily.DailyPostponedFrom);
                    values["DailySkippedOn"] = Format(daily.DailySkippedOn);
                    break;
                case TodoItem todo:
                    values["IsCompleted"] = Format(todo.IsCompleted);
                    values["TodoDueDate"] = Format(todo.TodoDueDate);
                    values["TodoRepeat"] = todo.TodoRepeat.ToString();
                    values["TodoRepeatInterval"] = Format(todo.TodoRepeatInterval);
                    values["TodoRepeatAnchorDay"] = Format(todo.TodoRepeatAnchorDay);
                    values["TodoRepeatEndDate"] = Format(todo.TodoRepeatEndDate);
                    values["TodoLastCompletedOn"] = Format(todo.TodoLastCompletedOn);
                    break;
            }

            AppendCsvRow(csv, BoardColumns.Select(column => values.GetValueOrDefault(column)));
        }

        return csv.ToString();
    }

    private static string BuildChecklistCsv(IReadOnlyList<BoardSyncItem> entries)
    {
        string[] columns = ["ItemId", "ItemTitle", "Section", "RowId", "Text", "IsDone", "DoneOn"];
        var csv = new StringBuilder();
        AppendCsvRow(csv, columns);

        foreach (var entry in entries)
        {
            foreach (var row in DailyChecklistJson.Parse(entry.Item.ChecklistJson))
            {
                AppendCsvRow(csv, [
                    entry.Item.Id.ToString("D", CultureInfo.InvariantCulture),
                    entry.Item.Title,
                    entry.Section.ToString(),
                    row.Id.ToString("D", CultureInfo.InvariantCulture),
                    row.Text,
                    Format(row.IsDone),
                    Format(row.DoneOn)
                ]);
            }
        }

        return csv.ToString();
    }

    private static string BuildActivityCsv(IReadOnlyList<UserActivityEventRecord> events)
    {
        string[] columns = ["OccurredAtUtc", "EventType", "BoardItemId", "DurationSeconds", "CustomLabel"];
        var csv = new StringBuilder();
        AppendCsvRow(csv, columns);

        foreach (var record in events)
        {
            AppendCsvRow(csv, [
                Format(record.OccurredAtUtc),
                record.EventType.ToString(),
                record.BoardItemId?.ToString("D", CultureInfo.InvariantCulture),
                Format(record.DurationSeconds),
                record.CustomLabel
            ]);
        }

        return csv.ToString();
    }

    private static string BuildReadme(UserDataExportDto data, bool hasAiChat, bool hasConflicts)
    {
        var readme = new StringBuilder();
        readme.AppendLine("Habitinator export");
        readme.AppendLine();
        readme.AppendLine(CultureInfo.InvariantCulture, $"Format version: {data.FormatVersion}");
        readme.AppendLine(CultureInfo.InvariantCulture, $"Exported at: {Format(data.ExportedAtUtc)}");
        readme.AppendLine(CultureInfo.InvariantCulture, $"Exported for local day: {Format(data.ExportedForLocalDay)}");
        readme.AppendLine(CultureInfo.InvariantCulture, $"Board items: {data.Items.Count}");
        readme.AppendLine(CultureInfo.InvariantCulture, $"Activity events: {data.Events.Count}");
        readme.AppendLine();
        readme.AppendLine("Files");
        readme.AppendLine(CultureInfo.InvariantCulture, $"* {JsonEntryName}: the complete backup. Import this file in Settings > Import data.");
        readme.AppendLine(CultureInfo.InvariantCulture, $"* {BoardEntryName}: one row per habit, daily, and to-do. Section-specific columns are empty for other sections.");
        readme.AppendLine(CultureInfo.InvariantCulture, $"* {ChecklistEntryName}: one row per checklist item. Join on ItemId to the board row.");
        readme.AppendLine(CultureInfo.InvariantCulture, $"* {ActivityEntryName}: one row per activity event.");
        if (hasAiChat)
        {
            readme.AppendLine(CultureInfo.InvariantCulture, $"* {AiChatEntryName}: the AI assistant chat history stored on this device. It is not part of the JSON backup and is not imported.");
        }

        if (hasConflicts)
        {
            readme.AppendLine(CultureInfo.InvariantCulture, $"* {ConflictsEntryName}: sync conflicts where a device version lost. The losing versions are kept for reference and are not imported.");
        }

        readme.AppendLine();
        readme.AppendLine("Notes");
        readme.AppendLine("* Dates are ISO-8601. Day-only columns use yyyy-MM-dd.");
        readme.AppendLine("* CSV is UTF-8 with a byte order mark for spreadsheet apps.");
        readme.AppendLine("* Empty cells mean the field does not apply to that section.");
        readme.AppendLine("* The JSON file is the only file that Habitinator can import.");
        return readme.ToString();
    }

    private static void AppendCsvRow(StringBuilder csv, IEnumerable<string?> values)
    {
        csv.Append(string.Join(",", values.Select(Escape)));
        csv.Append("\r\n");
    }

    private static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.IndexOfAny([',', '"', '\r', '\n']) < 0
            ? value
            : "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private static string Format(bool value) => value ? "true" : "false";

    private static string Format(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    private static string Format(double? value) => value?.ToString("R", CultureInfo.InvariantCulture) ?? string.Empty;

    private static string Format(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Format(DateOnly? value) => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;

    private static string Format(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Format(DateTimeOffset? value) => value?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty;

    private static string Format(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);

    private static void AddTextEntry(ZipArchive zip, string name, string content, bool bom)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(bom));
        writer.Write(content);
    }
}
