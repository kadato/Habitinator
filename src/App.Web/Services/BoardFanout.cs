using Npgsql;

namespace App.Web.Services;

/// <summary>
///     Carries board-change events between web instances. A write on one instance reaches the
///     clients connected to the others through this channel, so SignalR does not need a separate
///     backplane service.
/// </summary>
public static class BoardFanoutChannel
{
    public const string Name = "habitinator_board";
}

/// <summary>
///     Identifies this web process in a fanout payload. An instance skips the notification it
///     published, because it already sent the event to its own clients.
/// </summary>
public sealed class WebInstanceId
{
    public string Value { get; } = Guid.NewGuid().ToString("N");
}

/// <summary>Notifies every web instance that a user's board changed, so each instance can refresh its clients.</summary>
public interface IBoardFanoutPublisher
{
    Task PublishAsync(Guid userId, CancellationToken cancellationToken = default);
}

/// <summary>Single-instance fanout publisher that sends no PostgreSQL NOTIFY messages.</summary>
public sealed class NoOpBoardFanoutPublisher : IBoardFanoutPublisher
{
    public Task PublishAsync(Guid userId, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

public sealed class PostgresBoardFanoutPublisher(NpgsqlDataSource dataSource, WebInstanceId instanceId)
    : IBoardFanoutPublisher
{
    public async Task PublishAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("SELECT pg_notify(@channel, @payload)");
        command.Parameters.AddWithValue("channel", BoardFanoutChannel.Name);
        command.Parameters.AddWithValue("payload", BoardFanoutPayload.Format(userId, instanceId.Value));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

/// <summary>The payload is the user id and the instance that published it, separated by a pipe.</summary>
internal static class BoardFanoutPayload
{
    private const char Separator = '|';

    public static string Format(Guid userId, string instanceId) =>
        $"{userId:D}{Separator}{instanceId}";

    public static bool TryParse(string payload, out Guid userId, out string instanceId)
    {
        userId = Guid.Empty;
        instanceId = string.Empty;

        var separatorIndex = payload.IndexOf(Separator);
        if (separatorIndex <= 0 || separatorIndex == payload.Length - 1)
        {
            return false;
        }

        if (!Guid.TryParse(payload[..separatorIndex], out userId))
        {
            return false;
        }

        instanceId = payload[(separatorIndex + 1)..];
        return true;
    }
}
