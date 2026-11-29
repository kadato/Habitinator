using App.Shared.RCL;
using App.Web.Data;

using Microsoft.EntityFrameworkCore;

namespace App.Web.Services;

public sealed partial class BoardPersistenceService
{
    public async Task<int> RenameTagAsync(
        Guid userId,
        string oldTag,
        string newTag,
        CancellationToken cancellationToken = default)
    {
        var cleanedOld = oldTag.Trim();
        var cleanedNew = newTag.Trim();
        if (string.IsNullOrWhiteSpace(cleanedOld) || string.IsNullOrWhiteSpace(cleanedNew))
        {
            return 0;
        }

        // One set-based update replaces and dedupes the tag list in the database. The
        // previous version loaded every matching row into memory and rewrote it in C#.
        var updatedCount = await dbContext.Database.ExecuteSqlAsync($"""
            WITH parsed AS (
                SELECT "Id", ARRAY(
                    SELECT CASE
                               WHEN lower(btrim(t)) = lower(btrim({cleanedOld})) THEN btrim({cleanedNew})
                               ELSE btrim(t)
                           END
                    FROM unnest(string_to_array("Tags", ',')) WITH ORDINALITY AS u(t, ord)
                    WHERE btrim(t) <> ''
                    ORDER BY ord
                ) AS tags
                FROM "BoardItems"
                WHERE "UserId" = {userId}
                  AND "DeletedAtUtc" IS NULL
                  AND "Tags" IS NOT NULL
                  AND EXISTS (
                      SELECT 1
                      FROM unnest(string_to_array("Tags", ',')) AS existing
                      WHERE lower(btrim(existing)) = lower(btrim({cleanedOld}))
                  )
            ),
            deduped AS (
                SELECT "Id", ARRAY(
                    SELECT t
                    FROM (
                        SELECT DISTINCT ON (lower(t)) t, ord
                        FROM unnest(tags) WITH ORDINALITY AS u(t, ord)
                        ORDER BY lower(t), ord
                    ) first_seen
                    ORDER BY first_seen.ord
                ) AS tags
                FROM parsed
            )
            UPDATE "BoardItems" item
            SET "Tags" = NULLIF(array_to_string(deduped.tags, ','), ''),
                "UpdatedAtUtc" = {BoardTimestamps.UtcNow()}
            FROM deduped
            WHERE item."Id" = deduped."Id"
            """, cancellationToken);

        if (updatedCount > 0)
        {
            await boardChangeNotifier.NotifyBoardChangedAsync(userId, cancellationToken);
        }

        return updatedCount;
    }

    public async Task<int> DeleteTagAsync(
        Guid userId,
        string tag,
        CancellationToken cancellationToken = default)
    {
        var cleanedTag = tag.Trim();
        if (string.IsNullOrWhiteSpace(cleanedTag))
        {
            return 0;
        }

        var updatedCount = await dbContext.Database.ExecuteSqlAsync($"""
            WITH filtered AS (
                SELECT "Id", ARRAY(
                    SELECT btrim(t)
                    FROM unnest(string_to_array("Tags", ',')) WITH ORDINALITY AS u(t, ord)
                    WHERE btrim(t) <> ''
                      AND lower(btrim(t)) <> lower(btrim({cleanedTag}))
                    ORDER BY ord
                ) AS tags
                FROM "BoardItems"
                WHERE "UserId" = {userId}
                  AND "DeletedAtUtc" IS NULL
                  AND "Tags" IS NOT NULL
                  AND EXISTS (
                      SELECT 1
                      FROM unnest(string_to_array("Tags", ',')) AS existing
                      WHERE lower(btrim(existing)) = lower(btrim({cleanedTag}))
                  )
            )
            UPDATE "BoardItems" item
            SET "Tags" = NULLIF(array_to_string(filtered.tags, ','), ''),
                "UpdatedAtUtc" = {BoardTimestamps.UtcNow()}
            FROM filtered
            WHERE item."Id" = filtered."Id"
            """, cancellationToken);

        if (updatedCount > 0)
        {
            await boardChangeNotifier.NotifyBoardChangedAsync(userId, cancellationToken);
        }

        return updatedCount;
    }

    public async Task<string[]> GetDistinctTagsAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var readDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        // Active items only, matching the tag filter list. PostgreSQL splits the comma
        // list and dedupes case-insensitively. No tag rows reach the app server.
        var tags = await readDb.Database.SqlQuery<string>($"""
            SELECT DISTINCT ON (lower(btrim(tag))) btrim(tag) AS "Value"
            FROM "BoardItems" item
            CROSS JOIN LATERAL unnest(string_to_array(item."Tags", ',')) AS tag
            WHERE item."UserId" = {userId}
              AND item."DeletedAtUtc" IS NULL
              AND item."IsArchived" = false
              AND item."Tags" IS NOT NULL
              AND btrim(tag) <> ''
            ORDER BY lower(btrim(tag)), btrim(tag)
            """).ToListAsync(cancellationToken);

        return [.. tags];
    }

    private static string EscapeLikePattern(string value) =>
        value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
