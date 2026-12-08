using System.Text.Json;

using App.Shared.RCL.Models;
using App.Web.Tooling;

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
                case BoardToolCatalog.Names.GetBoardSummary:
                case BoardToolCatalog.Names.GetSnapshot:
                case BoardToolCatalog.Names.GetArchived:
                case BoardToolCatalog.Names.CreateItem:
                case BoardToolCatalog.Names.CreateItems:
                case BoardToolCatalog.Names.ToggleItem:
                case BoardToolCatalog.Names.HabitPlus:
                case BoardToolCatalog.Names.HabitMinus:
                    await ExecuteBoardToolAsync(toolName, root, userId, exec, cancellationToken);
                    break;

                case BoardToolCatalog.Names.RenameItem:
                case BoardToolCatalog.Names.SetDueDate:
                case BoardToolCatalog.Names.SetPriority:
                case BoardToolCatalog.Names.ArchiveItem:
                case BoardToolCatalog.Names.UnarchiveItem:
                case BoardToolCatalog.Names.UpdateTags:
                case BoardToolCatalog.Names.AppendNotes:
                case BoardToolCatalog.Names.SetDailyWeekdays:
                case BoardToolCatalog.Names.SetHabitWeekdays:
                    await ExecuteItemToolAsync(toolName, root, userId, exec, cancellationToken);
                    break;

                case BoardToolCatalog.Names.BatchToggleItems:
                case BoardToolCatalog.Names.ReorderItem:
                case BoardToolCatalog.Names.BulkArchive:
                case BoardToolCatalog.Names.BulkUnarchive:
                case BoardToolCatalog.Names.RenameTag:
                    await ExecuteBulkToolAsync(toolName, root, userId, exec, cancellationToken);
                    break;

                case BoardToolCatalog.Names.GetTimerSummary:
                case BoardToolCatalog.Names.GetActivityOverview:
                case BoardToolCatalog.Names.ListActivityEvents:
                case BoardToolCatalog.Names.LogPastActivity:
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
