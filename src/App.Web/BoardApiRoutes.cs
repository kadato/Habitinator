using System.Globalization;
using System.Text.Json;

using App.Shared.RCL;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Auth;
using App.Web.Data;
using App.Web.Services;

namespace App.Web;

internal static class BoardApiRoutes
{
    private const string IdempotencyKeyHeader = "Idempotency-Key";
    private const string JsonContentType = "application/json";
    private const string BoardProtocolVersionHeader = "X-Board-Protocol-Version";

    internal static JsonSerializerOptions Json => JsonDefaults.Api;

    internal static void MapBoardApi(this WebApplication app)
    {
        var boardApi = app.MapGroup("/api/board")
            .DisableAntiforgery()
            .RequireAuthorization("BoardOrJwt")
            .RequireRateLimiting("api");

        MapReadRoutes(boardApi);
        MapGeneralMutationRoutes(boardApi);
        MapHabitRoutes(boardApi);
        MapTodoRoutes(boardApi);
        MapDailyRoutes(boardApi);
    }

    private static void MapReadRoutes(RouteGroupBuilder boardApi)
    {
        boardApi.MapGet("/", ReadSnapshotAsync);
        boardApi.MapGet("/sync", ReadSyncDeltaAsync);
        boardApi.MapGet("/archived", ReadArchivedSnapshotAsync);
        boardApi.MapGet("/items/{itemId:guid}", ReadItemAsync);
        boardApi.MapGet("/streaks", ReadStreaksAsync);
    }

    private static async Task<IResult> ReadSnapshotAsync(
        HttpContext http,
        CurrentUserId user,
        BoardPersistenceService boardPersistenceService,
        CancellationToken cancellationToken)
    {
        if (!TryParseLimit(http.Request, out var limit, out var limitError))
        {
            return Results.BadRequest(new { detail = limitError });
        }

        http.Response.Headers[BoardProtocolVersionHeader] = BoardProtocolVersion.Current.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var snapshot = await boardPersistenceService.GetSnapshotAsync(user.Value, limit, cancellationToken);

        return Results.Json(snapshot, Json);
    }

    private static async Task<IResult> ReadSyncDeltaAsync(
        HttpRequest request,
        CurrentUserId user,
        BoardSyncDeltaService boardSyncDeltaService,
        CancellationToken cancellationToken)
    {
        request.HttpContext.Response.Headers[BoardProtocolVersionHeader] = BoardProtocolVersion.Current.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var cursorRaw = request.Query["cursor"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(cursorRaw))
        {
            return Results.BadRequest(new { detail = "Query parameter 'cursor' is required (ISO 8601 watermark)." });
        }

        int? limit = null;
        var limitRaw = request.Query["limit"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(limitRaw))
        {
            if (!int.TryParse(limitRaw, CultureInfo.InvariantCulture, out var parsed)
                || parsed < 1
                || parsed > BoardSyncDeltaService.SyncMaxPageSize)
            {
                return Results.BadRequest(new { detail = $"Invalid limit. Expected an integer between 1 and {BoardSyncDeltaService.SyncMaxPageSize}." });
            }

            limit = parsed;
        }

        BoardSyncDelta delta;
        try
        {
            delta = await boardSyncDeltaService.GetSyncDeltaAsync(user.Value, cursorRaw, limit, cancellationToken);
        }
        catch (FormatException)
        {
            return Results.BadRequest(new { detail = "Invalid cursor. Expected ISO-8601 DateTimeOffset or a server-issued page cursor." });
        }

        return Results.Json(delta, Json);
    }

    private static async Task<IResult> ReadArchivedSnapshotAsync(
        HttpContext http,
        CurrentUserId user,
        BoardPersistenceService boardPersistenceService)
    {
        if (!TryParseLimit(http.Request, out var limit, out var limitError))
        {
            return Results.BadRequest(new { detail = limitError });
        }

        http.Response.Headers[BoardProtocolVersionHeader] = BoardProtocolVersion.Current.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var snapshot = await boardPersistenceService.GetArchivedSnapshotAsync(user.Value, limit, http.RequestAborted);
        return Results.Json(snapshot, Json);
    }

    private static async Task<IResult> ReadItemAsync(
        Guid itemId,
        CurrentUserId user,
        BoardPersistenceService boardPersistenceService,
        CancellationToken cancellationToken)
    {
        var item = await boardPersistenceService.GetItemAsync(user.Value, itemId, cancellationToken);
        return item is null
            ? Results.NotFound()
            : Results.Json(item, Json);
    }

    private static async Task<IResult> ReadStreaksAsync(
        HttpContext http,
        CurrentUserId user,
        BoardPersistenceService boardPersistenceService,
        CancellationToken cancellationToken)
    {
        http.Response.Headers[BoardProtocolVersionHeader] = BoardProtocolVersion.Current.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var streaks = await boardPersistenceService.GetDailyStreakMapAsync(user.Value, cancellationToken);
        return Results.Json(streaks, Json);
    }

    private static bool TryParseLimit(HttpRequest request, out int? limit, out string? error)
    {
        limit = null;
        error = null;
        var raw = request.Query["limit"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        if (!int.TryParse(raw, CultureInfo.InvariantCulture, out var parsed)
            || parsed < 1
            || parsed > BoardPersistenceService.SnapshotMaxLimit)
        {
            error = $"Invalid limit. Expected an integer between 1 and {BoardPersistenceService.SnapshotMaxLimit}.";
            return false;
        }

        limit = parsed;
        return true;
    }

    private static void MapGeneralMutationRoutes(RouteGroupBuilder boardApi)
    {
        boardApi.MapPost("/{section}", HandleCreateItemAsync);
        boardApi.MapPut("/{section}/{itemId:guid}", HandleRenameItemAsync);
        boardApi.MapPost("/{section}/{itemId:guid}/archive", HandleArchiveItemAsync);
        boardApi.MapPost("/{section}/{itemId:guid}/unarchive", HandleUnarchiveItemAsync);
        boardApi.MapPost("/{section}/{itemId:guid}/move", HandleMoveItemAsync);
        boardApi.MapDelete("/{section}/{itemId:guid}", HandleDeleteItemAsync);
        boardApi.MapPost("/{section}/{itemId:guid}/toggle", HandleToggleItemAsync);
        boardApi.MapPost("/bulk-delete", HandleBulkDeleteAsync);
        boardApi.MapPost("/bulk-archive", HandleBulkArchiveAsync);
        boardApi.MapPost("/bulk-move", HandleBulkMoveAsync);
        boardApi.MapPost("/bulk-tags", HandleBulkTagsAsync);
        boardApi.MapPost("/bulk-due-date", HandleBulkDueDateAsync);
        boardApi.MapPost("/seed-demo", HandleSeedDemoAsync);
    }

    private static async Task<IResult> HandleSeedDemoAsync(
        CurrentUserId user,
        ApplicationDbContext db,
        IBoardChangeNotifier notifier,
        CancellationToken cancellationToken)
    {
        await Services.DemoGuestSeeder.SeedBoardIfMissingAsync(db, notifier, user.Value, cancellationToken);
        return Results.Ok(new { seeded = true });
    }

    internal sealed record BoardMutationContext(
        HttpContext Http,
        BoardPersistenceService Board,
        BoardIdempotencyService Idem,
        CancellationToken CancellationToken);

    private static async Task<IResult> ExecuteBoardMutationAsync(
        BoardMutationContext ctx,
        CurrentUserId user,
        string method,
        object? requestBody,
        Func<DateTimeOffset?, CancellationToken, Task<BoardMutationResult>> execute,
        int okStatus = StatusCodes.Status200OK)
    {
        var expected = ReadExpectedUpdatedAtUtc(ctx.Http.Request);
        var bodyJson = requestBody is null ? "" : (requestBody as string ?? JsonSerializer.Serialize(requestBody, Json));
        return await RunIdempotentAsync(ctx.Http, ctx.Idem, user.Value, method, bodyJson, async ct =>
        {
            var r = await execute(expected, ct);
            return MutationToOutcome(r, okStatus);
        }, ctx.CancellationToken);
    }

    private static async Task<IResult> HandleCreateItemAsync(
        [AsParameters] BoardMutationContext ctx,
        CurrentUserId user,
        BoardSection section,
        ItemTitleRequest request)
    {
        return await RunIdempotentAsync(ctx.Http, ctx.Idem, user.Value, "POST", JsonSerializer.Serialize(request, Json), async ct =>
        {
            var item = await ctx.Board.CreateItemAsync(
                user.Value, section, ZalgoSanitizer.SanitizeAndTrim(request.Title), request.ItemId, ct);
            return (StatusCodes.Status200OK, JsonSerializer.Serialize(item, Json), JsonContentType);
        }, ctx.CancellationToken);
    }

    private static Task<IResult> HandleRenameItemAsync(
        [AsParameters] BoardMutationContext ctx,
        CurrentUserId user,
        BoardSection section,
        Guid itemId,
        ItemTitleRequest request) =>
        ExecuteBoardMutationAsync(ctx, user, "PUT", request, (expected, ct) =>
            ctx.Board.RenameItemAsync(user.Value, section, itemId, ZalgoSanitizer.SanitizeAndTrim(request.Title), expected, ct));

    private static Task<IResult> HandleArchiveItemAsync(
        [AsParameters] BoardMutationContext ctx,
        CurrentUserId user,
        BoardSection section,
        Guid itemId) =>
        ExecuteBoardMutationAsync(ctx, user, "POST", null, (expected, ct) =>
            ctx.Board.ArchiveItemAsync(user.Value, section, itemId, expected, ct));

    private static Task<IResult> HandleUnarchiveItemAsync(
        [AsParameters] BoardMutationContext ctx,
        CurrentUserId user,
        BoardSection section,
        Guid itemId) =>
        ExecuteBoardMutationAsync(ctx, user, "POST", null, (expected, ct) =>
            ctx.Board.UnarchiveItemAsync(user.Value, section, itemId, expected, ct));

    private static Task<IResult> HandleMoveItemAsync(
        [AsParameters] BoardMutationContext ctx,
        CurrentUserId user,
        BoardSection section,
        Guid itemId,
        MoveItemRequest request) =>
        ExecuteBoardMutationAsync(ctx, user, "POST", request, (expected, ct) =>
            ctx.Board.MoveItemAsync(user.Value, section, itemId, request.TargetSection, expected, ct));

    private static Task<IResult> HandleDeleteItemAsync(
        [AsParameters] BoardMutationContext ctx,
        CurrentUserId user,
        BoardSection section,
        Guid itemId) =>
        ExecuteBoardMutationAsync(ctx, user, "DELETE", null, (expected, ct) =>
            ctx.Board.DeleteItemAsync(user.Value, section, itemId, expected, ct), okStatus: StatusCodes.Status204NoContent);

    private static Task<IResult> HandleToggleItemAsync(
        [AsParameters] BoardMutationContext ctx,
        CurrentUserId user,
        BoardSection section,
        Guid itemId) =>
        ExecuteBoardMutationAsync(ctx, user, "POST", null, (expected, ct) =>
            ctx.Board.ToggleItemAsync(user.Value, section, itemId, expected, ct));

    private static async Task<IResult> HandleBulkDeleteAsync(
        [AsParameters] BoardMutationContext ctx,
        CurrentUserId user,
        BulkItemIdsRequest request)
    {
        if (request.ItemIds.Count is < 1 or > 500)
        {
            return Results.BadRequest(new { detail = "ItemIds must contain between 1 and 500 items." });
        }

        return await RunIdempotentAsync(ctx.Http, ctx.Idem, user.Value, "POST", JsonSerializer.Serialize(request, Json), async ct =>
        {
            var deleted = await ctx.Board.BulkDeleteAsync(user.Value, request.ItemIds, ct);
            return (StatusCodes.Status200OK, JsonSerializer.Serialize(new BulkDeleteResponse(deleted), Json), JsonContentType);
        }, ctx.CancellationToken);
    }

    private static async Task<IResult> HandleBulkArchiveAsync(
        [AsParameters] BoardMutationContext ctx,
        CurrentUserId user,
        BulkItemIdsRequest request)
    {
        if (request.ItemIds.Count is < 1 or > 500)
        {
            return Results.BadRequest(new { detail = "ItemIds must contain between 1 and 500 items." });
        }

        return await RunIdempotentAsync(ctx.Http, ctx.Idem, user.Value, "POST", JsonSerializer.Serialize(request, Json), async ct =>
        {
            var items = await ctx.Board.BulkArchiveBestEffortAsync(user.Value, request.ItemIds, ct);
            return (StatusCodes.Status200OK, JsonSerializer.Serialize(items, Json), JsonContentType);
        }, ctx.CancellationToken);
    }

    private static async Task<IResult> HandleBulkMoveAsync(
        [AsParameters] BoardMutationContext ctx,
        CurrentUserId user,
        BulkMoveItemsRequest request)
    {
        if (request.ItemIds.Count is < 1 or > 500)
        {
            return Results.BadRequest(new { detail = "ItemIds must contain between 1 and 500 items." });
        }

        return await RunIdempotentAsync(ctx.Http, ctx.Idem, user.Value, "POST", JsonSerializer.Serialize(request, Json), async ct =>
        {
            var items = await ctx.Board.BulkMoveAsync(user.Value, request.ItemIds, request.TargetSection, ct);
            return (StatusCodes.Status200OK, JsonSerializer.Serialize(items, Json), JsonContentType);
        }, ctx.CancellationToken);
    }

    private static async Task<IResult> HandleBulkTagsAsync(
        [AsParameters] BoardMutationContext ctx,
        CurrentUserId user,
        BulkUpdateTagsRequest request)
    {
        if (request.Items.Count is < 1 or > 500)
        {
            return Results.BadRequest(new { detail = "Items must contain between 1 and 500 items." });
        }

        return await RunIdempotentAsync(ctx.Http, ctx.Idem, user.Value, "POST", JsonSerializer.Serialize(request, Json), async ct =>
        {
            var items = await ctx.Board.BulkUpdateTagsAsync(user.Value, request.Items, ct);
            return (StatusCodes.Status200OK, JsonSerializer.Serialize(items, Json), JsonContentType);
        }, ctx.CancellationToken);
    }

    private static async Task<IResult> HandleBulkDueDateAsync(
        [AsParameters] BoardMutationContext ctx,
        CurrentUserId user,
        BulkTodoDueDateRequest request)
    {
        if (request.ItemIds.Count is < 1 or > 500)
        {
            return Results.BadRequest(new { detail = "ItemIds must contain between 1 and 500 items." });
        }

        return await RunIdempotentAsync(ctx.Http, ctx.Idem, user.Value, "POST", JsonSerializer.Serialize(request, Json), async ct =>
        {
            var items = await ctx.Board.BulkUpdateTodoDueDatesAsync(user.Value, request.ItemIds, request.DueDate, ct);
            return (StatusCodes.Status200OK, JsonSerializer.Serialize(items, Json), JsonContentType);
        }, ctx.CancellationToken);
    }

    private static void MapHabitRoutes(RouteGroupBuilder boardApi)
    {
        boardApi.MapPost("/habits/{itemId:guid}/increment", HandleIncrementHabitAsync);
        boardApi.MapPost("/habits/{itemId:guid}/decrement", HandleDecrementHabitAsync);
        boardApi.MapPut("/habits/{itemId:guid}", HandleUpdateHabitAsync);
    }

    private static Task<IResult> HandleIncrementHabitAsync(
        [AsParameters] BoardMutationContext ctx,
        CurrentUserId user,
        Guid itemId) =>
        ExecuteBoardMutationAsync(ctx, user, "POST", null, (expected, ct) =>
            ctx.Board.IncrementHabitPlusAsync(user.Value, itemId, expected, ct));

    private static Task<IResult> HandleDecrementHabitAsync(
        [AsParameters] BoardMutationContext ctx,
        CurrentUserId user,
        Guid itemId) =>
        ExecuteBoardMutationAsync(ctx, user, "POST", null, (expected, ct) =>
            ctx.Board.IncrementHabitMinusAsync(user.Value, itemId, expected, ct));

    private static Task<IResult> HandleUpdateHabitAsync(
        [AsParameters] BoardMutationContext ctx,
        CurrentUserId user,
        Guid itemId,
        HabitUpdateRequest request) =>
        ExecuteBoardMutationAsync(ctx, user, "PUT", request, (expected, ct) =>
            ctx.Board.UpdateHabitAsync(user.Value, itemId, new UpdateHabitArgs(
                request.Title,
                request.Notes,
                request.Tags,
                request.TrackPlus,
                request.TrackMinus,
                request.ResetPeriod,
                request.Counter,
                request.NegativeCounter,
                DailyChecklistJson.Normalize(request.ChecklistJson),
                request.SortOrder,
                expected,
                request.TargetCount,
                HabitSchedule.Normalize(request.Weekdays),
                request.Priority), ct));

    private static void MapTodoRoutes(RouteGroupBuilder boardApi)
    {
        boardApi.MapPut("/todos/{itemId:guid}", HandleUpdateTodoAsync);
    }

    private static Task<IResult> HandleUpdateTodoAsync(
        [AsParameters] BoardMutationContext ctx,
        CurrentUserId user,
        Guid itemId,
        TodoUpdateRequest request) =>
        ExecuteBoardMutationAsync(ctx, user, "PUT", request, (expected, ct) =>
            ctx.Board.UpdateTodoAsync(user.Value, itemId, new UpdateTodoArgs(
                request.Title,
                request.Notes,
                request.Tags,
                DailyChecklistJson.Normalize(request.ChecklistJson),
                request.DueDate,
                request.SortOrder,
                expected,
                request.Repeat,
                request.RepeatInterval,
                request.RepeatEndDate,
                request.RepeatAnchorDay,
                request.Priority), ct));

    private static void MapDailyRoutes(RouteGroupBuilder boardApi)
    {
        boardApi.MapPut("/dailies/{itemId:guid}", HandleUpdateDailyAsync);
        boardApi.MapPost("/dailies/{itemId:guid}/complete-for-date", HandleCompleteDailyForDateAsync);
        boardApi.MapPost("/dailies/{itemId:guid}/skip-for-date", HandleSkipDailyForDateAsync);
        boardApi.MapPost("/dailies/{itemId:guid}/postpone", HandlePostponeDailyAsync);
    }

    private static Task<IResult> HandleUpdateDailyAsync(
        [AsParameters] BoardMutationContext ctx,
        CurrentUserId user,
        Guid itemId,
        DailyUpdateRequest request) =>
        ExecuteBoardMutationAsync(ctx, user, "PUT", request, (expected, ct) =>
            ctx.Board.UpdateDailyAsync(user.Value, itemId, new UpdateDailyArgs(
                request.Title,
                request.Notes,
                request.Tags,
                request.StartDate,
                request.Repeat,
                request.RepeatInterval,
                DailyChecklistJson.Normalize(request.ChecklistJson),
                request.Counter,
                request.SortOrder,
                expected,
                request.Weekdays,
                request.Priority,
                request.RestoreOccurrenceState,
                request.PostponedUntil,
                request.PostponedFrom,
                request.SkippedOn), ct));

    private static Task<IResult> HandleCompleteDailyForDateAsync(
        [AsParameters] BoardMutationContext ctx,
        CurrentUserId user,
        Guid itemId,
        DailyCompleteForDateRequest request) =>
        ExecuteBoardMutationAsync(ctx, user, "POST", request, (expected, ct) =>
            ctx.Board.CompleteDailyForDateAsync(user.Value, itemId, request.CompletedOn, expected, ct));

    private static Task<IResult> HandleSkipDailyForDateAsync(
        [AsParameters] BoardMutationContext ctx,
        CurrentUserId user,
        Guid itemId,
        DailySkipForDateRequest request) =>
        ExecuteBoardMutationAsync(ctx, user, "POST", request, (expected, ct) =>
            ctx.Board.SkipDailyForDateAsync(user.Value, itemId, request.SkippedOn, expected, ct));

    private static Task<IResult> HandlePostponeDailyAsync(
        [AsParameters] BoardMutationContext ctx,
        CurrentUserId user,
        Guid itemId,
        DailyPostponeRequest request) =>
        ExecuteBoardMutationAsync(ctx, user, "POST", request, (expected, ct) =>
            ctx.Board.PostponeDailyAsync(user.Value, itemId, request.Until, expected, ct));

    /// <summary>Runs a board mutation with the shared idempotency + optimistic-concurrency envelope.</summary>
    private static async Task<IResult> RunIdempotentAsync(
        HttpContext http,
        BoardIdempotencyService idem,
        Guid userId,
        string method,
        string bodyJson,
        Func<CancellationToken, Task<(int statusCode, string body, string? contentType)>> execute,
        CancellationToken cancellationToken)
    {
        var path = http.Request.Path.Value ?? "";
        var idempotencyKey = http.Request.Headers[IdempotencyKeyHeader].FirstOrDefault();
        if (idempotencyKey is { Length: > BoardIdempotencyService.MaxIdempotencyKeyLength })
        {
            return Results.Text(
                BoardIdempotencyService.IdempotencyKeyTooLongJson(),
                JsonContentType,
                statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            var outcome = await idem.RunAsync(
                userId,
                idempotencyKey,
                BoardIdempotencyService.ComputeFingerprintHex(method, path, bodyJson),
                () => execute(cancellationToken),
                cancellationToken);
            http.Response.Headers[BoardProtocolVersionHeader] = BoardProtocolVersion.Current.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return ToHttpResult(outcome);
        }
        catch (BoardIdempotencyFingerprintMismatchException)
        {
            return Results.Text(
                BoardIdempotencyService.IdempotencyMismatchJson(),
                JsonContentType,
                statusCode: StatusCodes.Status409Conflict);
        }
    }

    private static DateTimeOffset? ReadExpectedUpdatedAtUtc(HttpRequest request)
    {
        if (request.Headers.TryGetValue("X-Board-Expected-Updated-At-Utc", out var custom))
        {
            var s = custom.ToString();
            if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            {
                return d;
            }
        }

        if (request.Headers.TryGetValue("If-Match", out var etag))
        {
            var raw = etag.ToString().Trim();
            if (raw.StartsWith('"') && raw.EndsWith('"') && raw.Length > 1)
            {
                raw = raw[1..^1];
            }

            if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d2))
            {
                return d2;
            }
        }

        return null;
    }

    private static (int statusCode, string body, string? contentType) MutationToOutcome(BoardMutationResult r, int okStatus = 200) =>
        r.Status switch
        {
            BoardMutationStatus.Ok when r.Item is not null => (
                okStatus,
                JsonSerializer.Serialize(r.Item, Json),
                JsonContentType),
            BoardMutationStatus.Ok => (okStatus, "", null),
            BoardMutationStatus.NotFound => (404, "", null),
            BoardMutationStatus.Conflict => (
                409,
                JsonSerializer.Serialize(new { problem = "version_conflict", item = r.Item }, Json),
                JsonContentType),
            _ => (
                500,
                JsonSerializer.Serialize(new { detail = "Unexpected board mutation status." }, Json),
                JsonContentType)
        };

    private static IResult ToHttpResult((int statusCode, string body, string? contentType) o)
    {
        if (o.statusCode == StatusCodes.Status204NoContent)
        {
            return Results.NoContent();
        }

        if (o.statusCode == StatusCodes.Status404NotFound)
        {
            return Results.NotFound();
        }

        if (string.IsNullOrEmpty(o.body))
        {
            return Results.StatusCode(o.statusCode);
        }

        return Results.Text(o.body, o.contentType ?? JsonContentType, statusCode: o.statusCode);
    }
}
