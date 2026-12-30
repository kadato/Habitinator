using System.Data.Common;

using Microsoft.EntityFrameworkCore.Diagnostics;

namespace App.LocalBoard.Sqlite.Data;

/// <summary>
///     Applies per-connection SQLite performance PRAGMAs whenever a connection opens.
///     Connection-scoped settings like <c>synchronous</c>, <c>cache_size</c>,
///     <c>temp_store</c>, and <c>busy_timeout</c> do not persist across new connections.
/// </summary>
internal sealed class SqlitePragmaConnectionInterceptor : DbConnectionInterceptor
{
    internal static readonly SqlitePragmaConnectionInterceptor Instance = new();

    private const string PerConnectionPragmas = """
        PRAGMA synchronous = NORMAL;
        PRAGMA cache_size = -64000;
        PRAGMA temp_store = MEMORY;
        PRAGMA busy_timeout = 10000;
        """;

    private SqlitePragmaConnectionInterceptor()
    {
    }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        using var command = connection.CreateCommand();
        command.CommandText = PerConnectionPragmas;
        command.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = PerConnectionPragmas;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
