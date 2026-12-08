namespace App.Web.Tooling;

[Flags]
internal enum ToolSurfaces
{
    None = 0,
    Ai = 1,
    Mcp = 2
}

/// <summary>One operation, its name on each surface, and the capability it needs.</summary>
internal sealed record ToolDefinition(
    string Operation,
    string Title,
    string? AiName = null,
    string? McpName = null,
    bool ReadOnly = false,
    bool Destructive = false,
    bool OpenWorld = false,
    bool Idempotent = false)
{
    public ToolSurfaces Surfaces =>
        (AiName is null ? ToolSurfaces.None : ToolSurfaces.Ai)
        | (McpName is null ? ToolSurfaces.None : ToolSurfaces.Mcp);
}

/// <summary>
///     The one list of board tools. The in-app assistant and the MCP server use these name
///     constants in their schemas and attributes, so a rename is a compile error instead of a
///     silent drift. Tests check the surface sets, titles, and capability flags against the
///     actual MCP attributes and AI schemas.
/// </summary>
internal static class BoardToolCatalog
{
    internal static class Names
    {
        // Activity
        public const string GetOverview = "get_overview";
        public const string GetActivityOverview = "get_activity_overview";
        public const string GetDashboard = "get_dashboard";
        public const string GetDailyContributions = "get_daily_contributions";
        public const string GetHabitContributions = "get_habit_contributions";
        public const string GetDayDetail = "get_day_detail";
        public const string ListActivityEvents = "list_activity_events";
        public const string LogActivity = "log_activity";
        public const string LogPastActivity = "log_past_activity";

        // Board reads
        public const string GetBoardSummary = "get_board_summary";
        public const string GetSnapshot = "get_snapshot";
        public const string GetItem = "get_item";
        public const string GetArchived = "get_archived";
        public const string GetSyncDelta = "get_sync_delta";
        public const string GetStreaks = "get_streaks";
        public const string SearchItems = "search_items";
        public const string ListTags = "list_tags";

        // Board writes
        public const string CreateItem = "create_item";
        public const string CreateItems = "create_items";
        public const string BatchCreateItems = "batch_create_items";
        public const string ToggleItem = "toggle_item";
        public const string BatchToggleItems = "batch_toggle_items";
        public const string ReorderItem = "reorder_item";
        public const string RenameItem = "rename_item";
        public const string ArchiveItem = "archive_item";
        public const string BulkArchive = "bulk_archive";
        public const string UnarchiveItem = "unarchive_item";
        public const string BulkUnarchive = "bulk_unarchive";
        public const string DeleteItem = "delete_item";
        public const string SetDueDate = "set_due_date";
        public const string SetPriority = "set_priority";
        public const string UpdateTags = "update_tags";
        public const string AppendNotes = "append_notes";

        // Tags
        public const string RenameTag = "rename_tag";
        public const string DeleteTag = "delete_tag";

        // Habits
        public const string HabitPlus = "habit_plus";
        public const string HabitMinus = "habit_minus";
        public const string UpdateHabit = "update_habit";
        public const string SetHabitWeekdays = "set_habit_weekdays";

        // Dailies
        public const string DailyCompleteForDate = "daily_complete_for_date";
        public const string DailySkipForDate = "daily_skip_for_date";
        public const string UpdateDaily = "update_daily";
        public const string SetDailyWeekdays = "set_daily_weekdays";

        // To-dos
        public const string UpdateTodo = "update_todo";

        // Checklists
        public const string GetChecklist = "get_checklist";
        public const string AddChecklistItem = "add_checklist_item";
        public const string SetChecklistItemDone = "set_checklist_item_done";
        public const string RemoveChecklistItem = "remove_checklist_item";
        public const string SetChecklist = "set_checklist";

        // Data and settings
        public const string ExportData = "export_data";
        public const string ImportData = "import_data";
        public const string GetPreferences = "get_preferences";
        public const string PutPreferences = "put_preferences";
        public const string SetPreferencesJson = "set_preferences_json";
        public const string GetNotificationSettings = "get_notification_settings";
        public const string PutNotificationSettings = "put_notification_settings";
        public const string SetNotificationSettingsJson = "set_notification_settings_json";
        public const string GetDueDigest = "get_due_digest";

        // Timer
        public const string GetTimerSummary = "get_timer_summary";
        public const string LogTimerSession = "log_timer_session";
    }

    /// <summary>Canonical tool descriptions shared between MCP attributes and the in-app AI tool catalog.</summary>
    internal static class Descriptions
    {
        public const string GetBoardSummary =
            "Returns a summary of active habits, completed and pending dailies, active and overdue todos, and streaks. Output format is markdown or json.";
        public const string GetSnapshot =
            "Reads the full board mirror: habits, dailies, and todos with their IDs for mutations.";
        public const string GetArchived =
            "Reads archived habits, dailies, and todos with their IDs hidden from the active board.";
        public const string CreateItem =
            "Creates a Habit, Daily, or Todo on the user's board.";
        public const string CreateItems =
            "Creates multiple Habits, Dailies, or Todos in a single batch operation.";
        public const string ToggleItem =
            "Toggles a Daily or Todo between done and pending for today. For habits, use habit_plus or habit_minus.";
        public const string BatchToggleItems =
            "Toggles multiple dailies or todos between done and pending for today in one call. Habits cannot be toggled; use habit_plus or habit_minus.";
        public const string ReorderItem =
            "Moves an item to a zero-based position within its section list. Position 0 puts it first, and a value past the end puts it last.";
        public const string RenameItem =
            "Renames any habit, daily, or todo by ID.";
        public const string SetPriority =
            "Sets or clears the priority of a habit, daily, or todo. None clears it.";
        public const string ArchiveItem =
            "Archives a habit, daily, or todo so it hides from the active board.";
        public const string BulkArchive =
            "Archives multiple habits, dailies, or todos in one call so they hide from the active board. Reversible with bulk_unarchive.";
        public const string UnarchiveItem =
            "Restores an archived habit, daily, or todo to the active board.";
        public const string BulkUnarchive =
            "Restores multiple archived habits, dailies, or todos to the active board in one call.";
        public const string RenameTag =
            "Renames a tag across all items for the current user. Renaming a tag into an existing tag merges them.";
        public const string HabitPlus =
            "Increments a habit's positive counter.";
        public const string HabitMinus =
            "Increments a habit's negative counter.";
        public const string GetTimerSummary =
            "Returns focus timer statistics, Pomodoro sessions, and total focus minutes.";
        public const string GetActivityOverview =
            "Reads activity totals, focus minutes, streaks, and consistency for a period and optional tag.";
        public const string ListActivityEvents =
            "Lists activity events between two dates, newest first. Pass offset to read the next page.";
        public const string LogActivity =
            "Logs a habit tick, daily completion, or todo completion on a past or current local date.";
    }

    /// <summary>Canonical parameter descriptions shared between MCP parameter attributes and AI tool schemas.</summary>
    internal static class ParamDocs
    {
        public const string SummaryFormat = "Output format: 'markdown' or 'json'. Defaults to 'markdown'.";
        public const string ItemId = "The GUID of the item.";
        public const string ItemIds = "List of item GUIDs.";
        public const string Section = "Section: 'Habit', 'Daily', or 'Todo'.";
        public const string OptionalSection = "Optional section ('Habit', 'Daily', or 'Todo'). Auto-detected if omitted.";
        public const string OptionalDailyOrTodoSection = "Optional section ('Daily' or 'Todo'). Auto-detected if omitted.";
        public const string Title = "The title of the item (1 to 200 chars).";
        public const string Position = "Zero-based position within the section list.";
        public const string Priority = "Priority: None, Low, Medium, High, or Urgent. None clears it.";
        public const string OldTag = "Current tag name to rename.";
        public const string NewTag = "New tag name.";
        public const string StartDate = "Start date as yyyy-MM-dd.";
        public const string EndDate = "End date as yyyy-MM-dd.";
        public const string ActivityLimit = "Maximum events to return, from 1 to 200. Default is 50.";
        public const string ActivityOffset = "Events to skip before the page, newest first. Default is 0.";
        public const string TagFilter = "Optional tag filter, such as 'work'.";
    }

    /// <summary>Canonical enum string values shared between AI tool schemas and validation.</summary>
    internal static class Enums
    {
        public static readonly string[] SummaryFormats = ["markdown", "json"];
        public static readonly string[] Sections = ["Habit", "Daily", "Todo"];
        public static readonly string[] DailyOrTodoSections = ["Daily", "Todo"];
        public static readonly string[] Priorities = ["None", "Low", "Medium", "High", "Urgent"];
        public static readonly string[] RepeatRules = ["None", "Daily", "Weekly", "Monthly", "Yearly"];
        public static readonly string[] LogActivityEventTypes =
        [
            "HabitPlus", "HabitMinus", "DailyComplete", "DailyUncomplete",
            "TodoComplete", "TodoUncomplete", "DailySkip"
        ];
        public static readonly string[] AllActivityEventTypes =
        [
            "HabitPlus", "HabitMinus", "DailyComplete", "DailyUncomplete",
            "TodoComplete", "TodoUncomplete", "DailySkip", "TimerSession"
        ];
    }

    internal static IReadOnlyList<ToolDefinition> All { get; } =
    [
        // Activity
        new("activity.overview", "Get activity overview", Names.GetActivityOverview, Names.GetOverview, ReadOnly: true),
        new("activity.dashboard", "Get activity dashboard", McpName: Names.GetDashboard, ReadOnly: true),
        new("activity.daily_contributions", "Get daily contributions", McpName: Names.GetDailyContributions, ReadOnly: true),
        new("activity.habit_contributions", "Get habit contributions", McpName: Names.GetHabitContributions, ReadOnly: true),
        new("activity.day_detail", "Get activity day detail", McpName: Names.GetDayDetail, ReadOnly: true),
        new("activity.events", "List activity events", Names.ListActivityEvents, Names.ListActivityEvents, ReadOnly: true),
        new("activity.log", "Log activity event", Names.LogPastActivity, Names.LogActivity, OpenWorld: true, Idempotent: true),

        // Board reads
        new("board.summary", "Get board summary", Names.GetBoardSummary, Names.GetBoardSummary, ReadOnly: true),
        new("board.snapshot", "Get board snapshot", Names.GetSnapshot, Names.GetSnapshot, ReadOnly: true),
        new("board.item", "Get board item", McpName: Names.GetItem, ReadOnly: true),
        new("board.archived", "Get archived items", Names.GetArchived, Names.GetArchived, ReadOnly: true),
        new("board.sync_delta", "Get board sync delta", McpName: Names.GetSyncDelta, ReadOnly: true),
        new("board.streaks", "Get daily streaks", McpName: Names.GetStreaks, ReadOnly: true),
        new("board.search", "Search board items", McpName: Names.SearchItems, ReadOnly: true),
        new("board.tags", "List tags", McpName: Names.ListTags, ReadOnly: true),

        // Board writes
        new("item.create", "Create board item", Names.CreateItem, Names.CreateItem, OpenWorld: true),
        new("item.batch_create", "Batch create board items", Names.CreateItems, Names.BatchCreateItems, OpenWorld: true),
        new("item.toggle", "Toggle daily or todo", Names.ToggleItem, Names.ToggleItem, OpenWorld: true),
        new("item.batch_toggle", "Batch toggle dailies or todos", Names.BatchToggleItems, Names.BatchToggleItems, OpenWorld: true),
        new("item.reorder", "Reorder board item", Names.ReorderItem, Names.ReorderItem, OpenWorld: true, Idempotent: true),
        new("item.rename", "Rename board item", Names.RenameItem, Names.RenameItem, OpenWorld: true, Idempotent: true),
        new("item.archive", "Archive board item", Names.ArchiveItem, Names.ArchiveItem, OpenWorld: true, Idempotent: true),
        new("item.bulk_archive", "Bulk archive items", Names.BulkArchive, Names.BulkArchive, OpenWorld: true, Idempotent: true),
        new("item.unarchive", "Unarchive board item", Names.UnarchiveItem, Names.UnarchiveItem, OpenWorld: true, Idempotent: true),
        new("item.bulk_unarchive", "Bulk unarchive items", Names.BulkUnarchive, Names.BulkUnarchive, OpenWorld: true, Idempotent: true),
        new("item.delete", "Delete board item", McpName: Names.DeleteItem, Destructive: true, OpenWorld: true),
        new("todo.due_date", "Set to-do due date", Names.SetDueDate, OpenWorld: true, Idempotent: true),
        new("item.priority", "Set item priority", Names.SetPriority, Names.SetPriority, OpenWorld: true, Idempotent: true),
        new("item.tags", "Update item tags", Names.UpdateTags, OpenWorld: true, Idempotent: true),
        new("item.notes", "Append item notes", Names.AppendNotes, OpenWorld: true),

        // Tags
        new("tag.rename", "Rename tag across items", Names.RenameTag, Names.RenameTag, OpenWorld: true, Idempotent: true),
        new("tag.delete", "Delete tag across items", McpName: Names.DeleteTag, Destructive: true, OpenWorld: true),

        // Habits
        new("habit.plus", "Add habit plus tick", Names.HabitPlus, Names.HabitPlus, OpenWorld: true),
        new("habit.minus", "Add habit minus tick", Names.HabitMinus, Names.HabitMinus, OpenWorld: true),
        new("habit.update", "Update habit", McpName: Names.UpdateHabit, OpenWorld: true, Idempotent: true),
        new("habit.weekdays", "Set habit weekdays", Names.SetHabitWeekdays, OpenWorld: true, Idempotent: true),

        // Dailies
        new("daily.complete_for_date", "Complete daily for date", McpName: Names.DailyCompleteForDate, OpenWorld: true),
        new("daily.skip_for_date", "Skip daily for date", McpName: Names.DailySkipForDate, OpenWorld: true),
        new("daily.update", "Update daily", McpName: Names.UpdateDaily, OpenWorld: true, Idempotent: true),
        new("daily.weekdays", "Set daily weekdays", Names.SetDailyWeekdays, OpenWorld: true, Idempotent: true),

        // To-dos
        new("todo.update", "Update todo", McpName: Names.UpdateTodo, OpenWorld: true, Idempotent: true),

        // Checklists
        new("checklist.get", "Get checklist", McpName: Names.GetChecklist, ReadOnly: true),
        new("checklist.add", "Add checklist item", McpName: Names.AddChecklistItem, OpenWorld: true),
        new("checklist.set_item_done", "Set checklist item done", McpName: Names.SetChecklistItemDone, OpenWorld: true, Idempotent: true),
        new("checklist.remove_item", "Remove checklist item", McpName: Names.RemoveChecklistItem, OpenWorld: true),
        new("checklist.set", "Set checklist", McpName: Names.SetChecklist, OpenWorld: true, Idempotent: true),

        // Data and settings
        new("data.export", "Export user data", McpName: Names.ExportData, ReadOnly: true),
        new("data.import", "Import user data", McpName: Names.ImportData, Destructive: true, OpenWorld: true),
        new("preferences.get", "Get preferences", McpName: Names.GetPreferences, ReadOnly: true),
        new("preferences.put", "Update preferences", McpName: Names.PutPreferences, OpenWorld: true, Idempotent: true),
        new("preferences.set_json", "Replace preferences", McpName: Names.SetPreferencesJson, OpenWorld: true, Idempotent: true),
        new("notifications.get", "Get notification settings", McpName: Names.GetNotificationSettings, ReadOnly: true),
        new("notifications.put", "Update notification settings", McpName: Names.PutNotificationSettings, OpenWorld: true, Idempotent: true),
        new("notifications.set_json", "Replace notification settings", McpName: Names.SetNotificationSettingsJson, OpenWorld: true, Idempotent: true),
        new("reminders.due_digest", "Get due digest", McpName: Names.GetDueDigest, ReadOnly: true),

        // Timer
        new("timer.summary", "Get focus timer summary", Names.GetTimerSummary, Names.GetTimerSummary, ReadOnly: true),
        new("timer.log", "Log focus timer session", McpName: Names.LogTimerSession, OpenWorld: true, Idempotent: true)
    ];

    internal static IReadOnlyList<string> AiNames { get; } =
        [.. All.Where(definition => definition.AiName is not null).Select(definition => definition.AiName!)];

    internal static IReadOnlyList<string> McpNames { get; } =
        [.. All.Where(definition => definition.McpName is not null).Select(definition => definition.McpName!)];

    internal static ToolDefinition? FindAi(string name) =>
        All.FirstOrDefault(definition => string.Equals(definition.AiName, name, StringComparison.Ordinal));

    internal static ToolDefinition? FindMcp(string name) =>
        All.FirstOrDefault(definition => string.Equals(definition.McpName, name, StringComparison.Ordinal));
}
