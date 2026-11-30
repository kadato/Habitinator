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
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.GetBoardSummary,
                    ["description"] = "Returns a summary of today's active habits, completed/pending dailies, overdue and active todos, and streaks.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["format"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["enum"] = new JsonArray { "markdown", "json" },
                                ["description"] = "Format: 'markdown' or 'json'. Defaults to 'markdown'."
                            }
                        }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.GetSnapshot,
                    ["description"] = "Reads the full list of habits, dailies, and todos with their IDs for mutations.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject()
                    }
                }
            },
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.CreateItem,
                    ["description"] = "Creates a new item on the user's board (Habit, Daily, or Todo).",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["section"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["enum"] = new JsonArray { "Habit", "Daily", "Todo" },
                                ["description"] = "Which section to add to: 'Habit', 'Daily', or 'Todo'."
                            },
                            ["title"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "The title of the item."
                            },
                            ["notes"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "Optional notes or description."
                            },
                            ["tags"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "Optional comma-separated tags, e.g. 'work, health'."
                            },
                            ["dueDate"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "Optional due date for Todos (yyyy-MM-dd)."
                            }
                        },
                        ["required"] = new JsonArray { "section", "title" }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.ToggleItem,
                    ["description"] = "Toggles a Daily or Todo item between done and pending.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["itemId"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "The GUID of the item to toggle."
                            }
                        },
                        ["required"] = new JsonArray { "itemId" }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.HabitPlus,
                    ["description"] = "Increments a habit's positive counter.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["itemId"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "The GUID of the habit."
                            }
                        },
                        ["required"] = new JsonArray { "itemId" }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.HabitMinus,
                    ["description"] = "Increments a habit's negative counter.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["itemId"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "The GUID of the habit."
                            }
                        },
                        ["required"] = new JsonArray { "itemId" }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.GetTimerSummary,
                    ["description"] = "Returns focus timer statistics, Pomodoro sessions, and total focus minutes.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject()
                    }
                }
            },
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.GetActivityOverview,
                    ["description"] = "Reads activity totals, focus minutes, streaks, and consistency for the last 370 days or a calendar year. Use for weekly or monthly reviews.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["period"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "Period key: 'r370' for the last 370 days (default) or 'y<year>' for a calendar year."
                            },
                            ["tag"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "Optional tag filter, such as 'work'."
                            }
                        }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.ListActivityEvents,
                    ["description"] = "Lists activity events between two dates, newest first. Use for backfill checks and weekly retrospectives. Pass offset to read the next page.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["startDate"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "Start date as yyyy-MM-dd."
                            },
                            ["endDate"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "End date as yyyy-MM-dd."
                            },
                            ["eventType"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["enum"] = new JsonArray
                                {
                                    "HabitPlus", "HabitMinus", "DailyComplete", "DailyUncomplete",
                                    "TodoComplete", "TodoUncomplete", "DailySkip", "TimerSession"
                                },
                                ["description"] = "Optional event type filter."
                            },
                            ["limit"] = new JsonObject
                            {
                                ["type"] = "integer",
                                ["description"] = "Maximum events to return, from 1 to 200. Default is 50."
                            },
                            ["offset"] = new JsonObject
                            {
                                ["type"] = "integer",
                                ["description"] = "Events to skip before the page, newest first. Default is 0."
                            }
                        },
                        ["required"] = new JsonArray { "startDate", "endDate" }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.LogPastActivity,
                    ["description"] = "Logs a habit tick or a daily/to-do completion on a past date. Use toggle_item or habit_plus for today. Never guess: only log what the user confirms.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["eventType"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["enum"] = new JsonArray
                                {
                                    "HabitPlus", "HabitMinus", "DailyComplete", "DailyUncomplete",
                                    "TodoComplete", "TodoUncomplete", "DailySkip"
                                },
                                ["description"] = "The event to record."
                            },
                            ["itemId"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "The GUID of the habit, daily, or to-do."
                            },
                            ["date"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "Past local date as yyyy-MM-dd or 'yesterday'."
                            },
                            ["label"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "Optional short note stored with the event."
                            }
                        },
                        ["required"] = new JsonArray { "eventType", "itemId", "date" }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.RenameItem,
                    ["description"] = "Renames any habit, daily, or to-do by ID.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["itemId"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "The GUID of the item to rename."
                            },
                            ["title"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "The new title."
                            }
                        },
                        ["required"] = new JsonArray { "itemId", "title" }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.SetDueDate,
                    ["description"] = "Sets or clears a to-do due date. Use yyyy-MM-dd, or empty to clear.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["itemId"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "The GUID of the to-do."
                            },
                            ["dueDate"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "Due date yyyy-MM-dd, or empty to clear."
                            }
                        },
                        ["required"] = new JsonArray { "itemId" }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.ArchiveItem,
                    ["description"] = "Archives a habit, daily, or to-do by ID.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["itemId"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "The GUID of the item to archive."
                            }
                        },
                        ["required"] = new JsonArray { "itemId" }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.CreateItems,
                    ["description"] = "Creates multiple Habits, Dailies, or Todos in a single batch operation.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["items"] = new JsonObject
                            {
                                ["type"] = "array",
                                ["description"] = "List of items to create.",
                                ["items"] = new JsonObject
                                {
                                    ["type"] = "object",
                                    ["properties"] = new JsonObject
                                    {
                                        ["section"] = new JsonObject
                                        {
                                            ["type"] = "string",
                                            ["enum"] = new JsonArray { "Habit", "Daily", "Todo" },
                                            ["description"] = "Which section to add to: 'Habit', 'Daily', or 'Todo'."
                                        },
                                        ["title"] = new JsonObject
                                        {
                                            ["type"] = "string",
                                            ["description"] = "The title of the item."
                                        },
                                        ["notes"] = new JsonObject
                                        {
                                            ["type"] = "string",
                                            ["description"] = "Optional notes."
                                        },
                                        ["tags"] = new JsonObject
                                        {
                                            ["type"] = "string",
                                            ["description"] = "Optional comma-separated tags."
                                        },
                                        ["dueDate"] = new JsonObject
                                        {
                                            ["type"] = "string",
                                            ["description"] = "Optional due date for Todos (yyyy-MM-dd)."
                                        }
                                    },
                                    ["required"] = new JsonArray { "section", "title" }
                                }
                            }
                        },
                        ["required"] = new JsonArray { "items" }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.UpdateTags,
                    ["description"] = "Updates comma-separated tags for any item by ID.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["itemId"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "The GUID of the item."
                            },
                            ["tags"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "The comma-separated tags (or empty string to clear)."
                            }
                        },
                        ["required"] = new JsonArray { "itemId", "tags" }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.AppendNotes,
                    ["description"] = "Appends notes/description to any item by ID.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["itemId"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "The GUID of the item."
                            },
                            ["notes"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "Notes to append."
                            }
                        },
                        ["required"] = new JsonArray { "itemId", "notes" }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.SetDailyWeekdays,
                    ["description"] = "Sets which days of the week a Daily repeats on ('weekdays', 'weekends', 'all', or an integer bitmask 0-127).",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["itemId"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "The GUID of the Daily."
                            },
                            ["weekdays"] = new JsonObject
                            {
                                ["description"] = "Schedule specification: 'weekdays', 'weekends', 'all', or integer bitmask (0-127)."
                            }
                        },
                        ["required"] = new JsonArray { "itemId", "weekdays" }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = BoardToolCatalog.Names.SetHabitWeekdays,
                    ["description"] = "Sets which days of the week a Habit is due ('weekdays', 'weekends', 'all', or an integer bitmask 0-127). Use 'all' for every day.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["itemId"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "The GUID of the Habit."
                            },
                            ["weekdays"] = new JsonObject
                            {
                                ["description"] = "Schedule specification: 'weekdays', 'weekends', 'all', or integer bitmask (0-127)."
                            }
                        },
                        ["required"] = new JsonArray { "itemId", "weekdays" }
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
            if (item is JsonObject obj && obj["function"] is JsonObject fn)
            {
                var flatObj = new JsonObject
                {
                    ["type"] = "function",
                    ["name"] = fn["name"]?.GetValue<string>(),
                    ["description"] = fn["description"]?.GetValue<string>(),
                    ["parameters"] = fn["parameters"]?.DeepClone()
                };
                flat.Add(flatObj);
            }
        }
        return flat;
    }
}
