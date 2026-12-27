using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace App.Web.Mcp;

internal static class McpProgress
{
    public static async Task ReportAsync(
        McpServer server,
        RequestContext<CallToolRequestParams>? ctx,
        float progress,
        float? total,
        string message,
        CancellationToken cancellationToken)
    {
        var token = ctx?.Params?.ProgressToken;
        if (token is null)
        {
            return;
        }

        try
        {
            await server.SendNotificationAsync(
                NotificationMethods.ProgressNotification,
                new ProgressNotificationParams
                {
                    ProgressToken = token.Value,
                    Progress = new ProgressNotificationValue
                    {
                        Progress = progress,
                        Total = total,
                        Message = message,
                    },
                },
                serializerOptions: null,
                cancellationToken: cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable S2486, S108 // Progress is best effort. Stateless clients may not listen.
        catch (Exception)
        {
            // Stateless clients may not listen for progress notifications.
        }
#pragma warning restore S2486, S108
    }
}
