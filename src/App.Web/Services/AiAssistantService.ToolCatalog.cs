using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Tooling;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace App.Web.Services;

public sealed partial class AiAssistantService
{
    internal static JsonArray GetToolsSchema()
    {
        return
        [
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.GetBoardSummary,
                    [ToolSchemaKeys.Description] = "Returns a summary of today's active habits, completed/pending dailies, overdue and active todos, and streaks.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            ["format"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                ["enum"] = new JsonArray { "markdown", "json" },
                                [ToolSchemaKeys.Description] = "Format: 'markdown' or 'json'. Defaults to 'markdown'."
                            }
                        }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.GetSnapshot,
                    [ToolSchemaKeys.Description] = "Reads the full list of habits, dailies, and todos with their IDs for mutations.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject()
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.GetArchived,
                    [ToolSchemaKeys.Description] = "Reads archived habits, dailies, and to-dos with their IDs, so they can be restored with unarchive_item or bulk_unarchive.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            ["limit"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.Integer,
                                [ToolSchemaKeys.Description] = "Maximum rows to return, from 1 to 10000. Default is 200."
                            }
                        }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.CreateItem,
                    [ToolSchemaKeys.Description] = "Creates a Habit, Daily, or Todo on the user's board.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            [ToolSchemaKeys.Section] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                ["enum"] = new JsonArray { "Habit", ToolSchemaKeys.Daily, "Todo" },
                                [ToolSchemaKeys.Description] = "Which section to add to: 'Habit', 'Daily', or 'Todo'."
                            },
                            [ToolSchemaKeys.Title] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "The title of the item."
                            },
                            [ToolSchemaKeys.Notes] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "Optional notes or description."
                            },
                            ["tags"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "Optional comma-separated tags, such as 'work, health'."
                            },
                            ["dueDate"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "Optional due date for Todos as yyyy-MM-dd."
                            }
                        },
                        [ToolSchemaKeys.Required] = new JsonArray { ToolSchemaKeys.Section, ToolSchemaKeys.Title }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.ToggleItem,
                    [ToolSchemaKeys.Description] = "Toggles a Daily or Todo item between done and pending.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            [ToolSchemaKeys.ItemId] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "The GUID of the item to toggle."
                            }
                        },
                        [ToolSchemaKeys.Required] = new JsonArray { ToolSchemaKeys.ItemId }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.HabitPlus,
                    [ToolSchemaKeys.Description] = "Increments a habit's positive counter.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            [ToolSchemaKeys.ItemId] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "The GUID of the habit."
                            }
                        },
                        [ToolSchemaKeys.Required] = new JsonArray { ToolSchemaKeys.ItemId }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.HabitMinus,
                    [ToolSchemaKeys.Description] = "Increments a habit's negative counter.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            [ToolSchemaKeys.ItemId] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "The GUID of the habit."
                            }
                        },
                        [ToolSchemaKeys.Required] = new JsonArray { ToolSchemaKeys.ItemId }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.GetTimerSummary,
                    [ToolSchemaKeys.Description] = "Returns focus timer statistics, Pomodoro sessions, and total focus minutes.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject()
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.GetActivityOverview,
                    [ToolSchemaKeys.Description] = "Reads activity totals, focus minutes, streaks, and consistency for the last 370 days or a calendar year. Use for weekly or monthly reviews.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            ["period"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "Period key: 'r370' for the last 370 days, or 'y<year>' for a calendar year. The default is 'r370'."
                            },
                            ["tag"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "Optional tag filter, such as 'work'."
                            }
                        }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.ListActivityEvents,
                    [ToolSchemaKeys.Description] = "Lists activity events between two dates, newest first. Use for backfill checks and weekly retrospectives. Pass offset to read the next page.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            ["startDate"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "Start date as yyyy-MM-dd."
                            },
                            ["endDate"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "End date as yyyy-MM-dd."
                            },
                            ["eventType"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                ["enum"] = new JsonArray
                                {
                                    "HabitPlus", "HabitMinus", "DailyComplete", "DailyUncomplete",
                                    "TodoComplete", "TodoUncomplete", "DailySkip", "TimerSession"
                                },
                                [ToolSchemaKeys.Description] = "Optional event type filter."
                            },
                            ["limit"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.Integer,
                                [ToolSchemaKeys.Description] = "Maximum events to return, from 1 to 200. Default is 50."
                            },
                            ["offset"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.Integer,
                                [ToolSchemaKeys.Description] = "Events to skip before the page, newest first. Default is 0."
                            }
                        },
                        [ToolSchemaKeys.Required] = new JsonArray { "startDate", "endDate" }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.LogPastActivity,
                    [ToolSchemaKeys.Description] = "Logs a habit tick, a daily completion, or a to-do completion on a past date. Use toggle_item or habit_plus for today. Never guess. Only log what the user confirms.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            ["eventType"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                ["enum"] = new JsonArray
                                {
                                    "HabitPlus", "HabitMinus", "DailyComplete", "DailyUncomplete",
                                    "TodoComplete", "TodoUncomplete", "DailySkip"
                                },
                                [ToolSchemaKeys.Description] = "The event to record."
                            },
                            [ToolSchemaKeys.ItemId] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "The GUID of the habit, daily, or to-do."
                            },
                            ["date"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "Past local date as yyyy-MM-dd or 'yesterday'."
                            },
                            ["label"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "Optional short note stored with the event."
                            }
                        },
                        [ToolSchemaKeys.Required] = new JsonArray { "eventType", ToolSchemaKeys.ItemId, "date" }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.RenameItem,
                    [ToolSchemaKeys.Description] = "Renames any habit, daily, or to-do by ID.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            [ToolSchemaKeys.ItemId] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "The GUID of the item to rename."
                            },
                            [ToolSchemaKeys.Title] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "The new title."
                            }
                        },
                        [ToolSchemaKeys.Required] = new JsonArray { ToolSchemaKeys.ItemId, ToolSchemaKeys.Title }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.SetDueDate,
                    [ToolSchemaKeys.Description] = "Sets or clears a to-do due date and its repeat rule. Use yyyy-MM-dd, or empty to clear.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            [ToolSchemaKeys.ItemId] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "The GUID of the to-do."
                            },
                            ["dueDate"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "Due date yyyy-MM-dd, or empty to clear."
                            },
                            ["repeat"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                ["enum"] = new JsonArray { "None", ToolSchemaKeys.Daily, "Weekly", "Monthly", "Yearly" },
                                [ToolSchemaKeys.Description] = "Repeat rule. Omit to keep the current one. A repeat needs a due date."
                            },
                            ["repeatInterval"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.Integer,
                                [ToolSchemaKeys.Description] = "Repeat every N periods from 1 to 999. Omit to keep the current interval."
                            },
                            ["repeatEndDate"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "Last date the repeat may occur as yyyy-MM-dd, or empty for no end. Omit to keep."
                            }
                        },
                        [ToolSchemaKeys.Required] = new JsonArray { ToolSchemaKeys.ItemId }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.SetPriority,
                    [ToolSchemaKeys.Description] = "Sets or clears the priority of a habit, daily, or to-do. Use it instead of tagging an item urgent.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            [ToolSchemaKeys.ItemId] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "The GUID of the item."
                            },
                            ["priority"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                ["enum"] = new JsonArray { "None", "Low", "Medium", "High", "Urgent" },
                                [ToolSchemaKeys.Description] = "The new priority. None clears it."
                            }
                        },
                        [ToolSchemaKeys.Required] = new JsonArray { ToolSchemaKeys.ItemId, "priority" }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.ArchiveItem,
                    [ToolSchemaKeys.Description] = "Archives a habit, daily, or to-do by ID.",                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            [ToolSchemaKeys.ItemId] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "The GUID of the item to archive."
                            }
                        },
                        [ToolSchemaKeys.Required] = new JsonArray { ToolSchemaKeys.ItemId }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.BulkArchive,
                    [ToolSchemaKeys.Description] = "Archives several habits, dailies, or to-dos in one call. Archiving hides them from the active board and is reversible with bulk_unarchive. More than five items waits for the user to press Confirm archive in the tool card. Nothing is archived until then.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            [ToolSchemaKeys.ItemIds] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.Array,
                                [ToolSchemaKeys.Items] = new JsonObject { ["type"] = ToolSchemaKeys.String },
                                [ToolSchemaKeys.Description] = "The GUIDs of the items to archive."
                            }
                        },
                        [ToolSchemaKeys.Required] = new JsonArray { ToolSchemaKeys.ItemIds }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.BulkUnarchive,
                    [ToolSchemaKeys.Description] = "Restores several archived habits, dailies, or to-dos to the active board in one call.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            [ToolSchemaKeys.ItemIds] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.Array,
                                [ToolSchemaKeys.Items] = new JsonObject { ["type"] = ToolSchemaKeys.String },
                                [ToolSchemaKeys.Description] = "The GUIDs of the archived items to restore."
                            }
                        },
                        [ToolSchemaKeys.Required] = new JsonArray { ToolSchemaKeys.ItemIds }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.UnarchiveItem,
                    [ToolSchemaKeys.Description] = "Restores one archived habit, daily, or to-do to the active board by ID.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            [ToolSchemaKeys.ItemId] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "The GUID of the archived item to restore."
                            }
                        },
                        [ToolSchemaKeys.Required] = new JsonArray { ToolSchemaKeys.ItemId }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.BatchToggleItems,
                    [ToolSchemaKeys.Description] = "Toggles several dailies or to-dos between done and pending in one call. Habits cannot be toggled. Use habit_plus or habit_minus.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            [ToolSchemaKeys.ItemIds] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.Array,
                                [ToolSchemaKeys.Items] = new JsonObject { ["type"] = ToolSchemaKeys.String },
                                [ToolSchemaKeys.Description] = "The GUIDs of the dailies or to-dos to toggle."
                            },
                            [ToolSchemaKeys.Section] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                ["enum"] = new JsonArray { ToolSchemaKeys.Daily, "Todo" },
                                [ToolSchemaKeys.Description] = "Optional section for every item. Omit to detect each item's section."
                            }
                        },
                        [ToolSchemaKeys.Required] = new JsonArray { ToolSchemaKeys.ItemIds }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.ReorderItem,
                    [ToolSchemaKeys.Description] = "Moves an item to a zero-based position within its section. Position 0 puts it first, and a value past the end puts it last.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            [ToolSchemaKeys.ItemId] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "The GUID of the item to move."
                            },
                            ["position"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.Integer,
                                [ToolSchemaKeys.Description] = "Zero-based position within the section list."
                            },
                            [ToolSchemaKeys.Section] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                ["enum"] = new JsonArray { "Habit", ToolSchemaKeys.Daily, "Todo" },
                                [ToolSchemaKeys.Description] = "Optional section. Omit to detect the item's section."
                            }
                        },
                        [ToolSchemaKeys.Required] = new JsonArray { ToolSchemaKeys.ItemId, "position" }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.RenameTag,
                    [ToolSchemaKeys.Description] = "Renames a tag on every active item that carries it, including archived items. Renaming a tag into an existing tag merges them.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            ["oldTag"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "The current tag name."
                            },
                            ["newTag"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "The new tag name."
                            }
                        },
                        [ToolSchemaKeys.Required] = new JsonArray { "oldTag", "newTag" }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.CreateItems,
                    [ToolSchemaKeys.Description] = "Creates multiple Habits, Dailies, or Todos in a single batch operation.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            [ToolSchemaKeys.Items] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.Array,
                                [ToolSchemaKeys.Description] = "List of items to create.",
                                [ToolSchemaKeys.Items] = new JsonObject
                                {
                                    ["type"] = ToolSchemaKeys.Object,
                                    [ToolSchemaKeys.Properties] = new JsonObject
                                    {
                                        [ToolSchemaKeys.Section] = new JsonObject
                                        {
                                            ["type"] = ToolSchemaKeys.String,
                                            ["enum"] = new JsonArray { "Habit", ToolSchemaKeys.Daily, "Todo" },
                                            [ToolSchemaKeys.Description] = "Which section to add to: 'Habit', 'Daily', or 'Todo'."
                                        },
                                        [ToolSchemaKeys.Title] = new JsonObject
                                        {
                                            ["type"] = ToolSchemaKeys.String,
                                            [ToolSchemaKeys.Description] = "The title of the item."
                                        },
                                        [ToolSchemaKeys.Notes] = new JsonObject
                                        {
                                            ["type"] = ToolSchemaKeys.String,
                                            [ToolSchemaKeys.Description] = "Optional notes."
                                        },
                                        ["tags"] = new JsonObject
                                        {
                                            ["type"] = ToolSchemaKeys.String,
                                            [ToolSchemaKeys.Description] = "Optional comma-separated tags."
                                        },
                                        ["dueDate"] = new JsonObject
                                        {
                                            ["type"] = ToolSchemaKeys.String,
                                            [ToolSchemaKeys.Description] = "Optional due date for Todos as yyyy-MM-dd."
                                        }
                                    },
                                    [ToolSchemaKeys.Required] = new JsonArray { ToolSchemaKeys.Section, ToolSchemaKeys.Title }
                                }
                            }
                        },
                        [ToolSchemaKeys.Required] = new JsonArray { ToolSchemaKeys.Items }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.UpdateTags,
                    [ToolSchemaKeys.Description] = "Updates comma-separated tags for any item by ID.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            [ToolSchemaKeys.ItemId] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "The GUID of the item."
                            },
                            ["tags"] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "The comma-separated tags, or an empty string to clear."
                            }
                        },
                        [ToolSchemaKeys.Required] = new JsonArray { ToolSchemaKeys.ItemId, "tags" }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.AppendNotes,
                    [ToolSchemaKeys.Description] = "Appends notes to any item by ID.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            [ToolSchemaKeys.ItemId] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "The GUID of the item."
                            },
                            [ToolSchemaKeys.Notes] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "Notes to append."
                            }
                        },
                        [ToolSchemaKeys.Required] = new JsonArray { ToolSchemaKeys.ItemId, ToolSchemaKeys.Notes }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.SetDailyWeekdays,
                    [ToolSchemaKeys.Description] = "Sets which days of the week a Daily repeats on. Use 'weekdays', 'weekends', 'all', or an integer bitmask from 0 to 127.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            [ToolSchemaKeys.ItemId] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "The GUID of the Daily."
                            },
                            [ToolSchemaKeys.Weekdays] = new JsonObject
                            {
                                [ToolSchemaKeys.Description] = "Schedule specification: 'weekdays', 'weekends', 'all', or an integer bitmask from 0 to 127."
                            }
                        },
                        [ToolSchemaKeys.Required] = new JsonArray { ToolSchemaKeys.ItemId, ToolSchemaKeys.Weekdays }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = ToolSchemaKeys.Function,
                [ToolSchemaKeys.Function] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.SetHabitWeekdays,
                    [ToolSchemaKeys.Description] = "Sets which days of the week a Habit is due. Use 'weekdays', 'weekends', 'all', or an integer bitmask from 0 to 127. Use 'all' for every day.",
                    [ToolSchemaKeys.Parameters] = new JsonObject
                    {
                        ["type"] = ToolSchemaKeys.Object,
                        [ToolSchemaKeys.Properties] = new JsonObject
                        {
                            [ToolSchemaKeys.ItemId] = new JsonObject
                            {
                                ["type"] = ToolSchemaKeys.String,
                                [ToolSchemaKeys.Description] = "The GUID of the Habit."
                            },
                            [ToolSchemaKeys.Weekdays] = new JsonObject
                            {
                                [ToolSchemaKeys.Description] = "Schedule specification: 'weekdays', 'weekends', 'all', or an integer bitmask from 0 to 127."
                            }
                        },
                        [ToolSchemaKeys.Required] = new JsonArray { ToolSchemaKeys.ItemId, ToolSchemaKeys.Weekdays }
                    }
                }
            }
        ];
    }

    private static JsonArray GetFlatToolsSchema()
    {
        var schema = GetToolsSchema();
        var flat = new JsonArray();
        foreach (var item in schema)
        {
            if (item is JsonObject obj && obj[ToolSchemaKeys.Function] is JsonObject fn)
            {
                var flatObj = new JsonObject
                {
                    ["type"] = ToolSchemaKeys.Function,
                    ["name"] = fn["name"]?.GetValue<string>(),
                    [ToolSchemaKeys.Description] = fn[ToolSchemaKeys.Description]?.GetValue<string>(),
                    [ToolSchemaKeys.Parameters] = fn[ToolSchemaKeys.Parameters]?.DeepClone()
                };
                flat.Add(flatObj);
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
        public const string Daily = "Daily";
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
