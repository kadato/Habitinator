using System.ComponentModel;
using System.Text.Json;

using App.Shared.RCL.Services;
using App.Web.Services;
using App.Web.Tooling;

using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace App.Web.Mcp;

[McpServerToolType]
public sealed class DataTools(
    UserDataExportService export,
    UserDataImportService import,
    IHttpContextAccessor http)
{
    [McpServerTool(Name = BoardToolCatalog.Names.ExportData, Title = "Export user data", ReadOnly = true, OpenWorld = false, Destructive = false)]
    [Description("Exports the full user board, activity events, and settings as a JSON document. The server refuses exports above 50000 rows. Feed the JSON back to import_data to restore.")]
    public async Task<string> ExportData(
        McpServer server,
        RequestContext<CallToolRequestParams> ctx,
        CancellationToken cancellationToken = default)
    {
        await McpProgress.ReportAsync(server, ctx, 0, 1, "Starting export.", cancellationToken);
        var dto = await export.BuildAsync(McpUser.RequireId(http), cancellationToken);
        await McpProgress.ReportAsync(server, ctx, 1, 1, "Export done.", cancellationToken);
        return App.Shared.RCL.Services.SharedExportJson.Serialize(dto);
    }

    [McpServerTool(Name = BoardToolCatalog.Names.ImportData, Title = "Import user data", Destructive = true, OpenWorld = true)]
    [Description("Restores a board from the JSON document that export_data returns. Items missing from the file become tombstones. Ask the user for confirmation first, then retry with confirmToken set to CONFIRM.")]
    public async Task<string> ImportData(
        McpServer server,
        RequestContext<CallToolRequestParams> ctx,
        [Description("Export JSON document as produced by export_data. Keep it under a few MB.")]
        string json,
        [Description("Confirmation token. Pass CONFIRM to confirm. Omit on the first call.")]
        string? confirmToken = null,
        CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        if (!string.Equals(confirmToken, "CONFIRM", StringComparison.Ordinal)
            && !ConfirmImportAccepted(ctx, json))
        {
            if (server.IsMrtrSupported)
            {
                throw new InputRequiredException(new Dictionary<string, InputRequest>
                {
                    ["confirm_import"] = InputRequest.ForElicitation(new ElicitRequestParams
                    {
                        Message = "Import replaces the board. Confirm? Headless clients without elicitation: retry with confirmToken set to 'CONFIRM'.",
                        RequestedSchema = new ElicitRequestParams.RequestSchema
                        {
                            Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>
                            {
                                ["confirm"] = new ElicitRequestParams.BooleanSchema
                                {
                                    Description = "Confirm import",
                                    Default = false,
                                },
                            },
                            Required = ["confirm"],
                        },
                    }),
                }, requestState: McpConfirmState.Create(ctx.Server.Services, BoardToolCatalog.Names.ImportData, json ?? string.Empty));
            }

            throw new McpProtocolException(
                "Import replaces the board. Retry with confirmToken set to CONFIRM.",
                McpErrorCode.InvalidParams);
        }

        McpInput.CheckImportSize(json);
        await McpProgress.ReportAsync(server, ctx, 0, 1, "Starting import.", cancellationToken);
        UserDataExportDto? data;
        try
        {
            data = JsonSerializer.Deserialize<UserDataExportDto>(json, App.Shared.RCL.Services.JsonDefaults.Api);
        }
        catch (JsonException)
        {
            throw new McpFieldException("json",
                $"expected an export document as produced by export_data, got {McpInput.PreviewReceived(json)}.");
        }

        if (data is null)
        {
            throw new McpFieldException("json", "expected an export document as produced by export_data, got null.");
        }

        var result = await import.ImportAsync(userId, data, cancellationToken);
        await McpProgress.ReportAsync(server, ctx, 1, 1, "Import done.", cancellationToken);
        await McpNotifications.BoardChangedAsync(server, null, cancellationToken);
        return $"Imported {result.Items} items and {result.Events} events.";
    }

    private static bool ConfirmImportAccepted(RequestContext<CallToolRequestParams> ctx, string json)
    {
        if (ctx.Params?.InputResponses is null
            || !ctx.Params.InputResponses.TryGetValue("confirm_import", out var resp))
        {
            return false;
        }

        if (resp is null)
        {
            return false;
        }

        if (!McpConfirmState.Verify(ctx.Server.Services, ctx.Params.RequestState, BoardToolCatalog.Names.ImportData, json ?? string.Empty))
        {
            return false;
        }

        var elicit = resp.Deserialize(InputResponse.ElicitResultJsonTypeInfo);
        if (elicit is null || !elicit.IsAccepted || elicit.Content is null)
        {
            return false;
        }

        return elicit.Content.TryGetValue("confirm", out var value)
            && value.ValueKind == JsonValueKind.True;
    }
}
