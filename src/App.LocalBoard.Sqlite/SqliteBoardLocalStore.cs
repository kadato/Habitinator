#pragma warning disable S4158 // existingById fills from a chunked database query. The analyzer cannot track adds through Chunk plus awaited ToDictionaryAsync. The else branch handles new items.
using App.LocalBoard.Sqlite.Data;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services.Board.Local;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace App.LocalBoard.Sqlite;

public sealed class SqliteBoardLocalStore(
    IDbContextFactory<LocalBoardDbContext> dbFactory,
    ILogger<SqliteBoardLocalStore> logger) : IBoardLocalStore, IDisposable
{
    /// <summary>Bump when <see cref="EnsureSqliteBoardColumnsAsync" /> gains a migration step.</summary>
    internal const int CurrentSchemaVersion = 9;

    // PRAGMA does not accept parameters. Keep this in sync with CurrentSchemaVersion.
    private const string SetSchemaVersionSql = "PRAGMA user_version = 9;";

    private readonly SemaphoreSlim _schemaLock = new(1, 1);
    private volatile bool _schemaReady;

    public void Dispose()
    {
        _schemaLock.Dispose();
        GC.SuppressFinalize(this);
    }

    public async Task EnsureReadyAsync(CancellationToken cancellationToken = default)
    {
        if (_schemaReady)
        {
            return;
        }

        await _schemaLock.WaitAsync(cancellationToken);
        try
        {
            if (_schemaReady)
            {
                return;
            }

            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            await db.Database.EnsureCreatedAsync(cancellationToken);
            await EnsureSqliteBoardColumnsAsync(db, logger, cancellationToken);
            _schemaReady = true;
        }
        finally
        {
            _schemaLock.Release();
        }
    }

    public async Task<BoardStoreMeta> GetMetaAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var meta = await db.Meta.SingleOrDefaultAsync(m => m.Id == 1, cancellationToken);
        return new BoardStoreMeta
        {
            BoundUserKey = meta?.BoundUserKey,
            LastSyncCursorUtc = meta?.LastSyncCursorUtc,
            LastFullMirrorUtc = TryParseMirrorUtc(meta?.LastFullMirrorUtc),
            LastSyncedUtc = TryParseMirrorUtc(meta?.LastSyncedUtc)
        };
    }

    public async Task SetMetaAsync(BoardStoreMeta meta, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.Meta.SingleOrDefaultAsync(m => m.Id == 1, cancellationToken);
        if (row is null)
        {
            db.Meta.Add(new LocalBoardStoreMetaRow
            {
                Id = 1,
                BoundUserKey = meta.BoundUserKey,
                LastSyncCursorUtc = meta.LastSyncCursorUtc,
                LastFullMirrorUtc = FormatMirrorUtc(meta.LastFullMirrorUtc),
                LastSyncedUtc = FormatMirrorUtc(meta.LastSyncedUtc)
            });
        }
        else
        {
            row.BoundUserKey = meta.BoundUserKey;
            row.LastSyncCursorUtc = meta.LastSyncCursorUtc;
            row.LastFullMirrorUtc = FormatMirrorUtc(meta.LastFullMirrorUtc);
            row.LastSyncedUtc = FormatMirrorUtc(meta.LastSyncedUtc);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static DateTimeOffset? TryParseMirrorUtc(string? raw) =>
        DateTimeOffset.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed)
            ? parsed
            : null;

    private static string? FormatMirrorUtc(DateTimeOffset? value) =>
        value?.ToString("O", System.Globalization.CultureInfo.InvariantCulture);

    public async Task<IReadOnlyList<BoardLocalRow>> ListItemsAsync(string userKey, bool includeArchived, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var rows = await db.BoardItems.AsNoTracking()
            .Where(x => x.UserKey == userKey && (includeArchived || !x.IsArchived))
            .ToListAsync(cancellationToken);
        return rows.Select(row => row.Clone()).ToList();
    }

    public async Task<BoardLocalRow?> FindItemAsync(string userKey, Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.BoardItems.AsNoTracking()
            .FirstOrDefaultAsync(x => x.UserKey == userKey && x.Id == id, cancellationToken);
        return row?.Clone();
    }

    public async Task UpsertItemAsync(BoardLocalRow row, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await UpsertItemCoreAsync(db, row, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpsertItemsAsync(IReadOnlyList<BoardLocalRow> rows, CancellationToken cancellationToken = default)
    {
        if (rows.Count == 0)
        {
            return;
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var ids = rows.Select(r => r.Id).Distinct().ToList();
            var existingById = new Dictionary<Guid, LocalBoardItemRow>(ids.Count);
            foreach (var idChunk in Chunk(ids, 500))
            {
                var found = await db.BoardItems
                    .Where(x => idChunk.Contains(x.Id))
                    .ToListAsync(cancellationToken);
                foreach (var entity in found)
                {
                    existingById[entity.Id] = entity;
                }
            }

            foreach (var row in rows)
            {
                if (existingById.TryGetValue(row.Id, out var existing))
                {
                    if (!string.Equals(existing.UserKey, row.UserKey, StringComparison.Ordinal))
                    {
                        db.BoardItems.Remove(existing);
                        var created = LocalBoardItemRow.From(row);
                        db.BoardItems.Add(created);
                        existingById[row.Id] = created;
                    }
                    else
                    {
                        existing.CopyFrom(row);
                        existing.AwaitingServerCreate = row.AwaitingServerCreate;
                    }
                }
                else
                {
                    var created = LocalBoardItemRow.From(row);
                    db.BoardItems.Add(created);
                    existingById[row.Id] = created;
                }
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            try
            {
                await transaction.RollbackAsync(cancellationToken);
            }
            catch
            {
                // Keep the original failure. The transaction still rolls back when disposed.
            }

            throw;
        }
    }

    private static async Task UpsertItemCoreAsync(
        LocalBoardDbContext db,
        BoardLocalRow row,
        CancellationToken cancellationToken)
    {
        var existing = await db.BoardItems.FirstOrDefaultAsync(x => x.Id == row.Id && x.UserKey == row.UserKey, cancellationToken);
        if (existing is null)
        {
            // Guard against a stale row from another user reusing the same id.
            var foreign = await db.BoardItems.FirstOrDefaultAsync(x => x.Id == row.Id, cancellationToken);
            if (foreign is not null)
            {
                db.BoardItems.Remove(foreign);
            }

            db.BoardItems.Add(LocalBoardItemRow.From(row));
        }
        else
        {
            existing.CopyFrom(row);
            existing.AwaitingServerCreate = row.AwaitingServerCreate;
        }
    }

    public async Task DeleteItemAsync(string userKey, Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await db.BoardItems.Where(x => x.UserKey == userKey && x.Id == id).ExecuteDeleteAsync(cancellationToken);
    }

    public async Task DeleteAllItemsAsync(string userKey, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await db.BoardItems.Where(x => x.UserKey == userKey).ExecuteDeleteAsync(cancellationToken);
    }

    public async Task ReplaceAllItemsAsync(string userKey, IReadOnlyList<BoardLocalRow> rows, string? cursor, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await db.BoardItems.Where(x => x.UserKey == userKey).ExecuteDeleteAsync(cancellationToken);
            const int chunkSize = 500;
            for (var i = 0; i < rows.Count; i += chunkSize)
            {
                var chunk = rows.Skip(i).Take(chunkSize).Select(LocalBoardItemRow.From).ToList();
                db.BoardItems.AddRange(chunk);
                await db.SaveChangesAsync(cancellationToken);
            }

            var meta = await db.Meta.SingleOrDefaultAsync(m => m.Id == 1, cancellationToken);
            if (meta is null)
            {
                db.Meta.Add(new LocalBoardStoreMetaRow { Id = 1, LastSyncCursorUtc = cursor });
            }
            else
            {
                meta.LastSyncCursorUtc = cursor;
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task ApplyDeltaAsync(
        string userKey,
        IReadOnlyList<BoardItem> upserts,
        IReadOnlyList<Guid> deletedIds,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await DeleteDeltaItemsAsync(db, userKey, deletedIds, cancellationToken);
            if (upserts.Count > 0)
            {
                await UpsertDeltaItemsAsync(db, userKey, upserts, cancellationToken);
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    private static async Task DeleteDeltaItemsAsync(
        LocalBoardDbContext db,
        string userKey,
        IReadOnlyList<Guid> deletedIds,
        CancellationToken cancellationToken)
    {
        foreach (var idChunk in Chunk(deletedIds, 500))
        {
            await db.BoardItems
                .Where(x => x.UserKey == userKey && idChunk.Contains(x.Id))
                .ExecuteDeleteAsync(cancellationToken);
        }
    }

    private static async Task UpsertDeltaItemsAsync(
        LocalBoardDbContext db,
        string userKey,
        IReadOnlyList<BoardItem> upserts,
        CancellationToken cancellationToken)
    {
        var ids = upserts.Select(item => item.Id).Distinct().ToList();
        var existingById = await LoadItemsByIdAsync(db, userKey, ids, cancellationToken);
        foreach (var item in upserts)
        {
            var local = BoardLocalRow.FromModel(userKey, item, awaitingCreate: false);
            if (existingById.TryGetValue(item.Id, out var existing))
            {
                existing.UserKey = userKey;
                existing.CopyFrom(local);
            }
            else
            {
                db.BoardItems.Add(LocalBoardItemRow.From(local));
            }
        }
    }

    private static async Task<Dictionary<Guid, LocalBoardItemRow>> LoadItemsByIdAsync(
        LocalBoardDbContext db,
        string userKey,
        IReadOnlyList<Guid> ids,
        CancellationToken cancellationToken)
    {
        var existingById = new Dictionary<Guid, LocalBoardItemRow>();
        foreach (var idChunk in Chunk(ids, 500))
        {
            var chunkRows = await db.BoardItems
                .Where(x => x.UserKey == userKey && idChunk.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, cancellationToken);
            foreach (var kv in chunkRows)
            {
                existingById[kv.Key] = kv.Value;
            }
        }

        return existingById;
    }

    public async Task<IReadOnlyList<BoardOutboxEntry>> ListOutboxAsync(string userKey, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var rows = await db.Outbox.AsNoTracking()
            .Where(o => o.UserKey == userKey)
            .ToListAsync(cancellationToken);
        return rows.Select(ToLocal).ToList();
    }

    public async Task<BoardOutboxEntry?> FindOutboxAsync(Guid operationId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.Outbox.FindAsync([operationId], cancellationToken);
        return row is null ? null : ToLocal(row);
    }

    public async Task EnqueueOutboxAsync(BoardOutboxEntry entry, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        db.Outbox.Add(ToRow(entry));
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task ApplyItemMutationAsync(
        BoardLocalRow row,
        bool deleteItem,
        BoardOutboxEntry entry,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            if (deleteItem)
            {
                await db.BoardItems
                    .Where(x => x.UserKey == row.UserKey && x.Id == row.Id)
                    .ExecuteDeleteAsync(cancellationToken);
            }
            else
            {
                await UpsertItemCoreAsync(db, row, cancellationToken);
            }

            db.Outbox.Add(ToRow(entry));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            try
            {
                await transaction.RollbackAsync(cancellationToken);
            }
            catch
            {
                // Keep the original failure. The transaction still rolls back when disposed.
            }

            throw;
        }
    }

    public async Task ApplyItemMutationBatchAsync(
        IReadOnlyList<BoardLocalRow> rows,
        BoardOutboxEntry entry,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            foreach (var row in rows)
            {
                await UpsertItemCoreAsync(db, row, cancellationToken);
            }

            db.Outbox.Add(ToRow(entry));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            try
            {
                await transaction.RollbackAsync(cancellationToken);
            }
            catch
            {
                // Keep the original failure. The transaction still rolls back when disposed.
            }

            throw;
        }
    }

    public async Task ApplyBulkItemMutationsAsync(
        IReadOnlyList<BoardLocalRow> upsertRows,
        IReadOnlyList<Guid> deleteItemIds,
        string userKey,
        IReadOnlyList<BoardOutboxEntry> entries,
        IReadOnlyList<Guid>? supersededOutboxIds = null,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            if (upsertRows.Count > 0)
            {
                var upsertIds = upsertRows.Select(r => r.Id).Distinct().ToList();
                var existingById = new Dictionary<Guid, LocalBoardItemRow>(upsertIds.Count);
                foreach (var idChunk in Chunk(upsertIds, 500))
                {
                    var found = await db.BoardItems
                        .Where(x => x.UserKey == userKey && idChunk.Contains(x.Id))
                        .ToListAsync(cancellationToken);
                    foreach (var entity in found)
                    {
                        existingById[entity.Id] = entity;
                    }
                }

                foreach (var row in upsertRows)
                {
                    if (existingById.TryGetValue(row.Id, out var existing))
                    {
                        existing.CopyFrom(row);
                        existing.AwaitingServerCreate = row.AwaitingServerCreate;
                    }
                    else
                    {
                        db.BoardItems.Add(LocalBoardItemRow.From(row));
                    }
                }
            }

            if (deleteItemIds.Count > 0)
            {
                foreach (var idChunk in Chunk(deleteItemIds, 500))
                {
                    var toRemove = await db.BoardItems
                        .Where(x => x.UserKey == userKey && idChunk.Contains(x.Id))
                        .ToListAsync(cancellationToken);
                    if (toRemove.Count > 0)
                    {
                        db.BoardItems.RemoveRange(toRemove);
                    }
                }
            }

            foreach (var entry in entries)
            {
                db.Outbox.Add(ToRow(entry));
            }

            if (supersededOutboxIds is { Count: > 0 })
            {
                foreach (var idChunk in Chunk(supersededOutboxIds, 500))
                {
                    var dead = await db.Outbox
                        .Where(x => idChunk.Contains(x.OperationId))
                        .ToListAsync(cancellationToken);
                    if (dead.Count > 0)
                    {
                        db.Outbox.RemoveRange(dead);
                    }
                }
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            try
            {
                await transaction.RollbackAsync(cancellationToken);
            }
            catch
            {
                // Keep the original failure. The transaction still rolls back when disposed.
            }

            throw;
        }
    }

    public async Task UpdateOutboxAsync(BoardOutboxEntry entry, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var existing = await db.Outbox.FindAsync([entry.OperationId], cancellationToken);
        if (existing is null)
        {
            db.Outbox.Add(ToRow(entry));
        }
        else
        {
            CopyTo(entry, existing);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateOutboxBatchAsync(IReadOnlyList<BoardOutboxEntry> entries, CancellationToken cancellationToken = default)
    {
        if (entries.Count == 0)
        {
            return;
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var ids = entries.Select(e => e.OperationId).Distinct().ToList();
        var existingById = new Dictionary<Guid, BoardOutboxRow>();
        foreach (var idChunk in Chunk(ids, 500))
        {
            var rows = await db.Outbox
                .Where(o => idChunk.Contains(o.OperationId))
                .ToListAsync(cancellationToken);
            foreach (var row in rows)
            {
                existingById[row.OperationId] = row;
            }
        }

        foreach (var entry in entries)
        {
            if (existingById.TryGetValue(entry.OperationId, out var existing))
            {
                CopyTo(entry, existing);
            }
            else
            {
                db.Outbox.Add(ToRow(entry));
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static void CopyTo(BoardOutboxEntry entry, BoardOutboxRow row)
    {
        row.UserKey = entry.UserKey;
        row.Kind = entry.Kind;
        row.PayloadJson = entry.PayloadJson;
        row.BaseItemJson = entry.BaseItemJson;
        row.CreatedAtUtc = entry.CreatedAtUtc;
        row.AttemptCount = entry.AttemptCount;
        row.LastAttemptUtc = entry.LastAttemptUtc;
        row.LastError = entry.LastError;
        row.LastFailureWasTransient = entry.LastFailureWasTransient;
    }

    public async Task DeleteOutboxAsync(Guid operationId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await db.Outbox
            .Where(o => o.OperationId == operationId)
            .ExecuteDeleteAsync(cancellationToken);
    }

    public async Task DeleteOutboxBatchAsync(IReadOnlyList<Guid> operationIds, CancellationToken cancellationToken = default)
    {
        if (operationIds.Count == 0)
        {
            return;
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        foreach (var chunk in operationIds.Chunk(500))
        {
            await db.Outbox
                .Where(o => chunk.Contains(o.OperationId))
                .ExecuteDeleteAsync(cancellationToken);
        }
    }

    public async Task ClearOutboxForUserAsync(string userKey, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await db.Outbox.Where(o => o.UserKey == userKey).ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<bool> HasOutboxAsync(string userKey, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.Outbox.AnyAsync(o => o.UserKey == userKey, cancellationToken);
    }

    public async Task ClearAllStateAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await db.BoardItems.ExecuteDeleteAsync(cancellationToken);
        await db.Outbox.ExecuteDeleteAsync(cancellationToken);
        var meta = await db.Meta.SingleOrDefaultAsync(m => m.Id == 1, cancellationToken);
        if (meta is null)
        {
            db.Meta.Add(new LocalBoardStoreMetaRow { Id = 1 });
        }
        else
        {
            meta.BoundUserKey = null;
            meta.LastSyncCursorUtc = null;
            meta.LastFullMirrorUtc = null;
            meta.LastSyncedUtc = null;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public Task FlushAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    private static BoardOutboxEntry ToLocal(BoardOutboxRow row) => new()
    {
        OperationId = row.OperationId,
        UserKey = row.UserKey,
        Kind = row.Kind,
        PayloadJson = row.PayloadJson,
        BaseItemJson = row.BaseItemJson,
        CreatedAtUtc = row.CreatedAtUtc,
        AttemptCount = row.AttemptCount,
        LastAttemptUtc = row.LastAttemptUtc,
        LastError = row.LastError,
        LastFailureWasTransient = row.LastFailureWasTransient
    };

    private static BoardOutboxRow ToRow(BoardOutboxEntry entry) => new()
    {
        OperationId = entry.OperationId,
        UserKey = entry.UserKey,
        Kind = entry.Kind,
        PayloadJson = entry.PayloadJson,
        BaseItemJson = entry.BaseItemJson,
        CreatedAtUtc = entry.CreatedAtUtc,
        AttemptCount = entry.AttemptCount,
        LastAttemptUtc = entry.LastAttemptUtc,
        LastError = entry.LastError,
        LastFailureWasTransient = entry.LastFailureWasTransient
    };

    private static async Task EnsureSqliteBoardColumnsAsync(
        LocalBoardDbContext db,
        ILogger<SqliteBoardLocalStore> logger,
        CancellationToken cancellationToken)
    {
        var schemaVersion = await GetSchemaVersionAsync(db, cancellationToken);
        if (schemaVersion >= CurrentSchemaVersion)
        {
            return;
        }

        try
        {
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogTrace(ex, "Failed to enable WAL mode.");
        }

        var boardColumns = await GetTableColumnsAsync(db, "BoardItems", cancellationToken);
        var metaColumns = await GetTableColumnsAsync(db, "Meta", cancellationToken);
        var outboxColumns = await GetTableColumnsAsync(db, "Outbox", cancellationToken);
        await EnsureBoardItemColumnsAsync(db, boardColumns, cancellationToken);
        await EnsureMetaColumnsAsync(db, metaColumns, cancellationToken);
        await EnsureOutboxColumnsAsync(db, outboxColumns, cancellationToken);
        await EnsureBoardIndexesAsync(db, cancellationToken);
        await db.Database.ExecuteSqlRawAsync(SetSchemaVersionSql, cancellationToken);
    }

    private static async Task EnsureBoardItemColumnsAsync(
        LocalBoardDbContext db,
        HashSet<string> boardColumns,
        CancellationToken cancellationToken)
    {
        (string Column, string Ddl)[] boardMigrations =
        [
            ("ServerUpdatedAtUtc", "ALTER TABLE BoardItems ADD COLUMN ServerUpdatedAtUtc TEXT NULL;"),
            ("CreatedAtUtc", "ALTER TABLE BoardItems ADD COLUMN CreatedAtUtc TEXT NULL;"),
            ("IsArchived", "ALTER TABLE BoardItems ADD COLUMN IsArchived INTEGER NOT NULL DEFAULT 0;"),
            ("HabitPeriodStart", "ALTER TABLE BoardItems ADD COLUMN HabitPeriodStart TEXT NULL;"),
            ("HabitWeekdays", "ALTER TABLE BoardItems ADD COLUMN HabitWeekdays INTEGER NOT NULL DEFAULT 0;"),
            ("DailyWeekdays", "ALTER TABLE BoardItems ADD COLUMN DailyWeekdays INTEGER NOT NULL DEFAULT 0;"),
            ("DailyPostponedUntil", "ALTER TABLE BoardItems ADD COLUMN DailyPostponedUntil TEXT NULL;"),
            ("DailyPostponedFrom", "ALTER TABLE BoardItems ADD COLUMN DailyPostponedFrom TEXT NULL;"),
            ("TargetCount", "ALTER TABLE BoardItems ADD COLUMN TargetCount INTEGER NULL;"),
            ("DailySkippedOn", "ALTER TABLE BoardItems ADD COLUMN DailySkippedOn TEXT NULL;"),
            ("TodoRepeat", "ALTER TABLE BoardItems ADD COLUMN TodoRepeat INTEGER NOT NULL DEFAULT 0;"),
            ("TodoRepeatInterval", "ALTER TABLE BoardItems ADD COLUMN TodoRepeatInterval INTEGER NOT NULL DEFAULT 1;"),
            ("TodoRepeatAnchorDay", "ALTER TABLE BoardItems ADD COLUMN TodoRepeatAnchorDay INTEGER NULL;"),
            ("TodoRepeatEndDate", "ALTER TABLE BoardItems ADD COLUMN TodoRepeatEndDate TEXT NULL;"),
            ("TodoLastCompletedOn", "ALTER TABLE BoardItems ADD COLUMN TodoLastCompletedOn TEXT NULL;"),
            ("Priority", "ALTER TABLE BoardItems ADD COLUMN Priority INTEGER NOT NULL DEFAULT 0;")
        ];

        foreach (var (column, ddl) in boardMigrations)
        {
            if (!boardColumns.Contains(column))
            {
                await db.Database.ExecuteSqlRawAsync(ddl, cancellationToken);
            }
        }

        if (!boardColumns.Contains("SortOrder"))
        {
            await db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE BoardItems ADD COLUMN SortOrder REAL NULL;",
                cancellationToken);
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE BoardItems SET SortOrder = rowid WHERE SortOrder IS NULL;",
                cancellationToken);
        }
    }

    private static async Task EnsureMetaColumnsAsync(
        LocalBoardDbContext db,
        HashSet<string> metaColumns,
        CancellationToken cancellationToken)
    {
        if (!metaColumns.Contains("LastSyncCursorUtc"))
        {
            await db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE Meta ADD COLUMN LastSyncCursorUtc TEXT NULL;",
                cancellationToken);
        }

        if (!metaColumns.Contains("LastFullMirrorUtc"))
        {
            await db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE Meta ADD COLUMN LastFullMirrorUtc TEXT NULL;",
                cancellationToken);
        }

        if (!metaColumns.Contains("LastSyncedUtc"))
        {
            await db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE Meta ADD COLUMN LastSyncedUtc TEXT NULL;",
                cancellationToken);
        }
    }

    private static async Task EnsureOutboxColumnsAsync(
        LocalBoardDbContext db,
        HashSet<string> outboxColumns,
        CancellationToken cancellationToken)
    {
        if (!outboxColumns.Contains("BaseItemJson"))
        {
            await db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE Outbox ADD COLUMN BaseItemJson TEXT NULL;",
                cancellationToken);
        }

        if (!outboxColumns.Contains("LastFailureWasTransient"))
        {
            await db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE Outbox ADD COLUMN LastFailureWasTransient INTEGER NOT NULL DEFAULT 0;",
                cancellationToken);
        }
    }

    private static async Task EnsureBoardIndexesAsync(LocalBoardDbContext db, CancellationToken cancellationToken)
    {
        // Indexes are idempotent and cheap. Keep them outside the version gate so
        // a database restored from an odd state still gets the expected indexes.
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS IX_BoardItems_UserKey_Section ON BoardItems (UserKey, Section);",
            cancellationToken);
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS IX_BoardItems_UserKey_IsArchived ON BoardItems (UserKey, IsArchived);",
            cancellationToken);
        // Older builds created a second index over the same columns under a
        // different name. Drop it before ensuring the model index exists.
        await db.Database.ExecuteSqlRawAsync(
            "DROP INDEX IF EXISTS IX_Outbox_UserKey_Created;",
            cancellationToken);
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS IX_Outbox_UserKey_CreatedAtUtc ON Outbox (UserKey, CreatedAtUtc);",
            cancellationToken);
    }

    private static async Task<int> GetSchemaVersionAsync(LocalBoardDbContext db, CancellationToken cancellationToken)
    {
        var connection = db.Database.GetDbConnection();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }

        var value = await cmd.ExecuteScalarAsync(cancellationToken);
        return value is null ? 0 : Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static IEnumerable<IReadOnlyList<T>> Chunk<T>(IReadOnlyList<T> source, int size)
    {
        for (var i = 0; i < source.Count; i += size)
        {
            yield return source.Skip(i).Take(Math.Min(size, source.Count - i)).ToList();
        }
    }

    private static async Task<HashSet<string>> GetTableColumnsAsync(
        LocalBoardDbContext db,
        string table,
        CancellationToken cancellationToken)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var connection = db.Database.GetDbConnection();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = table switch
        {
            "BoardItems" => "PRAGMA table_info(BoardItems);",
            "Meta" => "PRAGMA table_info(Meta);",
            "Outbox" => "PRAGMA table_info(Outbox);",
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, "Only internal tables can be inspected.")
        };
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            columns.Add(reader.GetString(1));
        }

        return columns;
    }
}
