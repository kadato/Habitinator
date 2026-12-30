using App.Web.Auth;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace App.Web.Hubs;

[Authorize("BoardOrJwt")]
public sealed class BoardHub : Hub
{
    public static string UserGroupName(Guid userId)
    {
        return $"board-user:{userId:D}";
    }

    /// <summary>Lightweight liveness probe used by mobile clients on OS resume.</summary>
#pragma warning disable S2325 // SignalR only exposes instance methods on hubs.
    public Task Ping() => Task.CompletedTask;
#pragma warning restore S2325

    public override async Task OnConnectedAsync()
    {
        if (AuthenticatedUserId.TryGet(Context.User) is { } userId)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, UserGroupName(userId));
        }

        await base.OnConnectedAsync();
    }
}
