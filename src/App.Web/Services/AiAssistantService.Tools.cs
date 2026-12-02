using System.Text.Json;

using App.Shared.RCL.Models;

namespace App.Web.Services;

public sealed partial class AiAssistantService
{
    internal async Task<AiToolExecution> ExecuteToolAsync(
        Guid userId,
        string toolName,
        string argumentsJson,
        CancellationToken cancellationToken)
    {
        var exec = new AiToolExecution
        {
            ToolName = toolName,
            Arguments = argumentsJson
        };

        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            var root = doc.RootElement;

            switch (toolName)
            {
                case "get_board_summary":
                case "get_snapshot":
                case "get_archived":
                case "create_item":
                case "create_items":
                case "toggle_item":
                case "habit_plus":
                case "habit_minus":
                    await ExecuteBoardToolAsync(toolName, root, userId, exec, cancellationToken);
                    break;

                case "rename_item":
                case "set_due_date":
                case "set_priority":
                case "archive_item":
                case "unarchive_item":
                case "update_tags":
                case "append_notes":
                case "set_daily_weekdays":
                case "set_habit_weekdays":
                    await ExecuteItemToolAsync(toolName, root, userId, exec, cancellationToken);
                    break;

                case "batch_toggle_items":
                case "reorder_item":
                case "bulk_archive":
                case "bulk_unarchive":
                case "rename_tag":
                    await ExecuteBulkToolAsync(toolName, root, userId, exec, cancellationToken);
                    break;

                case "get_timer_summary":
                case "get_activity_overview":
                case "list_activity_events":
                case "log_past_activity":
                    await ExecuteActivityToolAsync(toolName, root, userId, exec, cancellationToken);
                    break;

                default:
                    exec.Result = $"Unknown tool '{toolName}'.";
                    exec.IsSuccess = false;
                    break;
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error executing AI tool {Tool}", toolName);
            exec.Result = $"Tool execution error: {ex.Message}";
            exec.IsSuccess = false;
        }

        return exec;
    }
}
