using System.Text.Json.Nodes;

using App.Web.Tooling;

namespace App.Web.Services;

public sealed partial class AiAssistantService
{
    internal static JsonArray GetToolsSchema() =>
    [
        Tool(
            BoardToolCatalog.Names.GetBoardSummary,
            BoardToolCatalog.Descriptions.GetBoardSummary,
            ObjSchema(new JsonObject
            {
                ["format"] = EnumProp(BoardToolCatalog.ParamDocs.SummaryFormat, BoardToolCatalog.Enums.SummaryFormats)
            })),
        Tool(
            BoardToolCatalog.Names.GetSnapshot,
            BoardToolCatalog.Descriptions.GetSnapshot,
            ObjSchema(new JsonObject())),
        Tool(
            BoardToolCatalog.Names.GetArchived,
            BoardToolCatalog.Descriptions.GetArchived,
            ObjSchema(new JsonObject
            {
                ["limit"] = Prop(ToolSchemaKeys.Integer, "Maximum rows to return, from 1 to 10000. Default is 200.")
            })),
        Tool(
            BoardToolCatalog.Names.CreateItem,
            BoardToolCatalog.Descriptions.CreateItem,
            ItemDraftSchema(
                notesDescription: "Optional notes or description.",
                tagsDescription: "Optional comma-separated tags, such as 'work, health'.")),
        SingleItemTool(
            BoardToolCatalog.Names.ToggleItem,
            BoardToolCatalog.Descriptions.ToggleItem,
            BoardToolCatalog.ParamDocs.ItemId),
        SingleItemTool(
            BoardToolCatalog.Names.HabitPlus,
            BoardToolCatalog.Descriptions.HabitPlus,
            BoardToolCatalog.ParamDocs.ItemId),
        SingleItemTool(
            BoardToolCatalog.Names.HabitMinus,
            BoardToolCatalog.Descriptions.HabitMinus,
            BoardToolCatalog.ParamDocs.ItemId),
        Tool(
            BoardToolCatalog.Names.GetTimerSummary,
            BoardToolCatalog.Descriptions.GetTimerSummary,
            ObjSchema(new JsonObject())),
        Tool(
            BoardToolCatalog.Names.GetActivityOverview,
            BoardToolCatalog.Descriptions.GetActivityOverview,
            ObjSchema(new JsonObject
            {
                ["period"] = Prop(ToolSchemaKeys.String, "Period key: 'r370' for the last 370 days, or 'y<year>' for a calendar year. The default is 'r370'."),
                ["tag"] = Prop(ToolSchemaKeys.String, BoardToolCatalog.ParamDocs.TagFilter)
            })),
        Tool(
            BoardToolCatalog.Names.ListActivityEvents,
            BoardToolCatalog.Descriptions.ListActivityEvents,
            ObjSchema(
                new JsonObject
                {
                    ["startDate"] = Prop(ToolSchemaKeys.String, BoardToolCatalog.ParamDocs.StartDate),
                    ["endDate"] = Prop(ToolSchemaKeys.String, BoardToolCatalog.ParamDocs.EndDate),
                    ["eventType"] = EnumProp(
                        "Optional event type filter.",
                        BoardToolCatalog.Enums.AllActivityEventTypes),
                    ["limit"] = Prop(ToolSchemaKeys.Integer, BoardToolCatalog.ParamDocs.ActivityLimit),
                    ["offset"] = Prop(ToolSchemaKeys.Integer, BoardToolCatalog.ParamDocs.ActivityOffset)
                },
                "startDate", "endDate")),
        Tool(
            BoardToolCatalog.Names.LogPastActivity,
            BoardToolCatalog.Descriptions.LogActivity + " Use toggle_item or habit_plus for today. Never guess; only log what the user confirms.",
            ObjSchema(
                new JsonObject
                {
                    ["eventType"] = EnumProp(
                        "The event to record.",
                        BoardToolCatalog.Enums.LogActivityEventTypes),
                    [ToolSchemaKeys.ItemId] = Prop(ToolSchemaKeys.String, BoardToolCatalog.ParamDocs.ItemId),
                    ["date"] = Prop(ToolSchemaKeys.String, "Past local date as yyyy-MM-dd or 'yesterday'."),
                    ["label"] = Prop(ToolSchemaKeys.String, "Optional short note stored with the event.")
                },
                "eventType", ToolSchemaKeys.ItemId, "date")),
        Tool(
            BoardToolCatalog.Names.RenameItem,
            BoardToolCatalog.Descriptions.RenameItem,
            ObjSchema(
                new JsonObject
                {
                    [ToolSchemaKeys.ItemId] = Prop(ToolSchemaKeys.String, BoardToolCatalog.ParamDocs.ItemId),
                    [ToolSchemaKeys.Title] = Prop(ToolSchemaKeys.String, BoardToolCatalog.ParamDocs.Title)
                },
                ToolSchemaKeys.ItemId, ToolSchemaKeys.Title)),
        Tool(
            BoardToolCatalog.Names.SetDueDate,
            "Sets or clears a to-do due date and its repeat rule. Use yyyy-MM-dd, or empty to clear.",
            ObjSchema(
                new JsonObject
                {
                    [ToolSchemaKeys.ItemId] = Prop(ToolSchemaKeys.String, BoardToolCatalog.ParamDocs.ItemId),
                    ["dueDate"] = Prop(ToolSchemaKeys.String, "Due date yyyy-MM-dd, or empty to clear."),
                    ["repeat"] = EnumProp("Repeat rule. Omit to keep the current one. A repeat needs a due date.", BoardToolCatalog.Enums.RepeatRules),
                    ["repeatInterval"] = Prop(ToolSchemaKeys.Integer, "Repeat every N periods from 1 to 999. Omit to keep the current interval."),
                    ["repeatEndDate"] = Prop(ToolSchemaKeys.String, "Last date the repeat may occur as yyyy-MM-dd, or empty for no end. Omit to keep.")
                },
                ToolSchemaKeys.ItemId)),
        Tool(
            BoardToolCatalog.Names.SetPriority,
            BoardToolCatalog.Descriptions.SetPriority + " Use it instead of tagging an item urgent.",
            ObjSchema(
                new JsonObject
                {
                    [ToolSchemaKeys.ItemId] = Prop(ToolSchemaKeys.String, BoardToolCatalog.ParamDocs.ItemId),
                    ["priority"] = EnumProp(BoardToolCatalog.ParamDocs.Priority, BoardToolCatalog.Enums.Priorities)
                },
                ToolSchemaKeys.ItemId, "priority")),
        SingleItemTool(
            BoardToolCatalog.Names.ArchiveItem,
            BoardToolCatalog.Descriptions.ArchiveItem,
            BoardToolCatalog.ParamDocs.ItemId),
        BulkItemsTool(
            BoardToolCatalog.Names.BulkArchive,
            BoardToolCatalog.Descriptions.BulkArchive + " More than five items waits for the user to press Confirm archive in the tool card.",
            BoardToolCatalog.ParamDocs.ItemIds),
        BulkItemsTool(
            BoardToolCatalog.Names.BulkUnarchive,
            BoardToolCatalog.Descriptions.BulkUnarchive,
            BoardToolCatalog.ParamDocs.ItemIds),
        SingleItemTool(
            BoardToolCatalog.Names.UnarchiveItem,
            BoardToolCatalog.Descriptions.UnarchiveItem,
            BoardToolCatalog.ParamDocs.ItemId),
        Tool(
            BoardToolCatalog.Names.BatchToggleItems,
            BoardToolCatalog.Descriptions.BatchToggleItems,
            ObjSchema(
                new JsonObject
                {
                    [ToolSchemaKeys.ItemIds] = StringArrayProp(BoardToolCatalog.ParamDocs.ItemIds),
                    [ToolSchemaKeys.Section] = EnumProp(BoardToolCatalog.ParamDocs.OptionalDailyOrTodoSection, BoardToolCatalog.Enums.DailyOrTodoSections)
                },
                ToolSchemaKeys.ItemIds)),
        Tool(
            BoardToolCatalog.Names.ReorderItem,
            BoardToolCatalog.Descriptions.ReorderItem,
            ObjSchema(
                new JsonObject
                {
                    [ToolSchemaKeys.ItemId] = Prop(ToolSchemaKeys.String, BoardToolCatalog.ParamDocs.ItemId),
                    ["position"] = Prop(ToolSchemaKeys.Integer, BoardToolCatalog.ParamDocs.Position),
                    [ToolSchemaKeys.Section] = EnumProp(BoardToolCatalog.ParamDocs.OptionalSection, BoardToolCatalog.Enums.Sections)
                },
                ToolSchemaKeys.ItemId, "position")),
        Tool(
            BoardToolCatalog.Names.RenameTag,
            BoardToolCatalog.Descriptions.RenameTag,
            ObjSchema(
                new JsonObject
                {
                    ["oldTag"] = Prop(ToolSchemaKeys.String, BoardToolCatalog.ParamDocs.OldTag),
                    ["newTag"] = Prop(ToolSchemaKeys.String, BoardToolCatalog.ParamDocs.NewTag)
                },
                "oldTag", "newTag")),
        Tool(
            BoardToolCatalog.Names.CreateItems,
            BoardToolCatalog.Descriptions.CreateItems,
            ObjSchema(
                new JsonObject
                {
                    [ToolSchemaKeys.Items] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Array,
                        [ToolSchemaKeys.Description] = "List of items to create.",
                        [ToolSchemaKeys.Items] = ItemDraftSchema(
                            notesDescription: "Optional notes.",
                            tagsDescription: "Optional comma-separated tags.")
                    }
                },
                ToolSchemaKeys.Items)),
        Tool(
            BoardToolCatalog.Names.UpdateTags,
            "Updates comma-separated tags for any item by ID.",
            ObjSchema(
                new JsonObject
                {
                    [ToolSchemaKeys.ItemId] = Prop(ToolSchemaKeys.String, "The GUID of the item."),
                    ["tags"] = Prop(ToolSchemaKeys.String, "The comma-separated tags, or an empty string to clear.")
                },
                ToolSchemaKeys.ItemId, "tags")),
        Tool(
            BoardToolCatalog.Names.AppendNotes,
            "Appends notes to any item by ID.",
            ObjSchema(
                new JsonObject
                {
                    [ToolSchemaKeys.ItemId] = Prop(ToolSchemaKeys.String, "The GUID of the item."),
                    [ToolSchemaKeys.Notes] = Prop(ToolSchemaKeys.String, "Notes to append.")
                },
                ToolSchemaKeys.ItemId, ToolSchemaKeys.Notes)),
        WeekdaysTool(
            BoardToolCatalog.Names.SetDailyWeekdays,
            "Sets which days of the week a Daily repeats on. Use 'weekdays', 'weekends', 'all', or an integer bitmask from 0 to 127.",
            "The GUID of the Daily."),
        WeekdaysTool(
            BoardToolCatalog.Names.SetHabitWeekdays,
            "Sets which days of the week a Habit is due. Use 'weekdays', 'weekends', 'all', or an integer bitmask from 0 to 127. Use 'all' for every day.",
            "The GUID of the Habit.")
    ];

    private static JsonObject Tool(string name, string description, JsonObject parameters) => new()
    {
        ["type"] = ToolSchemaKeys.Function,
        [ToolSchemaKeys.Function] = new JsonObject
        {
            ["name"] = name,
            [ToolSchemaKeys.Description] = description,
            [ToolSchemaKeys.Parameters] = parameters
        }
    };

    private static JsonObject SingleItemTool(string name, string description, string idDescription) =>
        Tool(
            name,
            description,
            ObjSchema(
                new JsonObject { [ToolSchemaKeys.ItemId] = Prop(ToolSchemaKeys.String, idDescription) },
                ToolSchemaKeys.ItemId));

    private static JsonObject BulkItemsTool(string name, string description, string idsDescription) =>
        Tool(
            name,
            description,
            ObjSchema(
                new JsonObject { [ToolSchemaKeys.ItemIds] = StringArrayProp(idsDescription) },
                ToolSchemaKeys.ItemIds));

    private static JsonObject WeekdaysTool(string name, string description, string idDescription) =>
        Tool(
            name,
            description,
            ObjSchema(
                new JsonObject
                {
                    [ToolSchemaKeys.ItemId] = Prop(ToolSchemaKeys.String, idDescription),
                    [ToolSchemaKeys.Weekdays] = new JsonObject
                    {
                        [ToolSchemaKeys.Description] = "Schedule specification: 'weekdays', 'weekends', 'all', or an integer bitmask from 0 to 127."
                    }
                },
                ToolSchemaKeys.ItemId, ToolSchemaKeys.Weekdays));

    private static JsonObject ItemDraftSchema(string notesDescription, string tagsDescription) =>
        ObjSchema(
            new JsonObject
            {
                [ToolSchemaKeys.Section] = EnumProp(BoardToolCatalog.ParamDocs.Section, BoardToolCatalog.Enums.Sections),
                [ToolSchemaKeys.Title] = Prop(ToolSchemaKeys.String, BoardToolCatalog.ParamDocs.Title),
                [ToolSchemaKeys.Notes] = Prop(ToolSchemaKeys.String, notesDescription),
                ["tags"] = Prop(ToolSchemaKeys.String, tagsDescription),
                ["dueDate"] = Prop(ToolSchemaKeys.String, "Optional due date for Todos as yyyy-MM-dd.")
            },
            ToolSchemaKeys.Section, ToolSchemaKeys.Title);

    private static JsonObject ObjSchema(JsonObject properties, params string[] required)
    {
        var schema = new JsonObject
        {
            ["type"] = ToolSchemaKeys.Object,
            [ToolSchemaKeys.Properties] = properties
        };
        if (required.Length > 0)
        {
            var reqArray = new JsonArray();
            foreach (var name in required)
            {
                reqArray.Add(name);
            }

            schema[ToolSchemaKeys.Required] = reqArray;
        }

        return schema;
    }

    private static JsonObject Prop(string type, string description) => new()
    {
        ["type"] = type,
        [ToolSchemaKeys.Description] = description
    };

    private static JsonObject EnumProp(string description, params string[] values)
    {
        var arr = new JsonArray();
        foreach (var value in values)
        {
            arr.Add(value);
        }

        return new JsonObject
        {
            ["type"] = ToolSchemaKeys.String,
            ["enum"] = arr,
            [ToolSchemaKeys.Description] = description
        };
    }

    private static JsonObject StringArrayProp(string description) => new()
    {
        ["type"] = ToolSchemaKeys.Array,
        [ToolSchemaKeys.Items] = new JsonObject { ["type"] = ToolSchemaKeys.String },
        [ToolSchemaKeys.Description] = description
    };

    private static JsonArray GetFlatToolsSchema()
    {
        var schema = GetToolsSchema();
        var flat = new JsonArray();
        foreach (var item in schema)
        {
            if (item is JsonObject obj && obj[ToolSchemaKeys.Function] is JsonObject fn)
            {
                flat.Add(new JsonObject
                {
                    ["type"] = ToolSchemaKeys.Function,
                    ["name"] = fn["name"]?.GetValue<string>(),
                    [ToolSchemaKeys.Description] = fn[ToolSchemaKeys.Description]?.GetValue<string>(),
                    [ToolSchemaKeys.Parameters] = fn[ToolSchemaKeys.Parameters]?.DeepClone()
                });
            }
        }

        return flat;
    }

    private static class ToolSchemaKeys
    {
        public const string Function = "function";
        public const string Description = "description";
        public const string Parameters = "parameters";
        public const string Object = "object";
        public const string Properties = "properties";
        public const string String = "string";
        public const string Integer = "integer";
        public const string Section = "section";
        public const string Title = "title";
        public const string Notes = "notes";
        public const string Required = "required";
        public const string ItemId = "itemId";
        public const string ItemIds = "itemIds";
        public const string Array = "array";
        public const string Items = "items";
        public const string Weekdays = "weekdays";
    }
}
