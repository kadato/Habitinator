using App.Shared.RCL.Hubs;
using App.Web.Hubs;

using Microsoft.AspNetCore.SignalR;

namespace App.Web.Services;

/// <summary>Sends the board-change event to the clients connected to this web instance.</summary>
public interface IBoardHubFanout
{
    Task SendBoardChangedAsync(Guid userId);

    Task SendBoardChangedAsync(Guid userId, string? excludedConnectionId) =>
        SendBoardChangedAsync(userId);
}

public sealed class BoardHubFanout(IHubContext<BoardHub> hub, ILogger<BoardHubFanout> logger) : IBoardHubFanout
{
    public Task SendBoardChangedAsync(Guid userId) =>
        SendBoardChangedAsync(userId, excludedConnectionId: null);

    public async Task SendBoardChangedAsync(Guid userId, string? excludedConnectionId)
    {
        // Call SendCoreAsync with an empty arg list. SendAsync(hub, cancelToken) can bind to
        // SendAsync(string, object? arg1, CancellationToken) and pass the token as a hub payload.
        // Serializing that payload can fail, and the failure then shows up as a random save or API
        // error after the database commit.
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var groupName = BoardHub.UserGroupName(userId);
            var target = string.IsNullOrWhiteSpace(excludedConnectionId)
                ? hub.Clients.Group(groupName)
                : hub.Clients.GroupExcept(groupName, excludedConnectionId);
            await target.SendCoreAsync(BoardHubClient.BoardChanged, [], cts.Token);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "SignalR board change notification failed for user {UserId}.", userId);
            AppTelemetry.RecordFanoutFailure();
        }
    }
}
