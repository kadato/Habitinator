using System.Net;
using System.Text.Json;

using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services.Remote;

public sealed class RemoteBoardDataService : IBoardDataService
{
    private readonly IHttpClientFactory _http;
    private readonly IActivityStatisticsReader? _statsReader;
    private readonly bool _markStatsStaleOnly;
    private readonly Lock _streaksCacheLock = new();
    private Dictionary<Guid, int>? _cachedStreaks;
    private DateTime _streaksCachedAtUtc = DateTime.MinValue;
    private long _streaksCacheGeneration;
    private static readonly TimeSpan StreaksCacheTtl = TimeSpan.FromSeconds(60);

    public void InvalidateStreaksCache()
    {
        lock (_streaksCacheLock)
        {
            _cachedStreaks = null;
            _streaksCachedAtUtc = DateTime.MinValue;
            _streaksCacheGeneration++;
        }
    }

    public RemoteBoardDataService(
        IHttpClientFactory http,
        IActivityStatisticsReader? statsReader = null,
        bool markStatsStaleOnly = false)
    {
        _http = http;
        _statsReader = statsReader;
        _markStatsStaleOnly = markStatsStaleOnly;
    }

    private void NotifyStatsMutated()
    {
        if (_markStatsStaleOnly)
        {
            _statsReader?.MarkStale();
        }
        else
        {
            _statsReader?.InvalidateCache();
        }
    }

    private HttpClient Client => _http.CreateClient("api");

    private static void AddMutationHeaders(HttpRequestMessage req, Guid operationId, DateTimeOffset? expectedUpdatedAtUtc)
    {
        if (operationId != Guid.Empty)
        {
            req.Headers.TryAddWithoutValidation("Idempotency-Key", operationId.ToString("D"));
        }

        if (expectedUpdatedAtUtc is { } e)
        {
            req.Headers.TryAddWithoutValidation("X-Board-Expected-Updated-At-Utc", e.ToString("O"));
        }
    }

    private static async Task ThrowIfConflictAsync(HttpResponseMessage res, CancellationToken cancellationToken)
    {
        if (res.StatusCode != HttpStatusCode.Conflict)
        {
            return;
        }

        var body = await res.Content.ReadAsStringAsync(cancellationToken);
        throw new BoardRemoteConflictException(body, res.Headers.Date);
    }

    public const int SyncPageSize = 500;
    public const int SyncMaxPages = 10;

    public async Task<BoardSyncDelta?> TryGetSyncDeltaAsync(string cursor, CancellationToken cancellationToken = default)
    {
        return await TryGetSyncDeltaAsync(cursor, SyncPageSize, cancellationToken);
    }

    public async Task<BoardSyncDelta?> TryGetSyncDeltaAsync(string cursor, int limit, CancellationToken cancellationToken = default)
    {
        using var res = await Client.GetAsync(
            $"api/board/sync?cursor={Uri.EscapeDataString(cursor)}&limit={limit}",
            cancellationToken);
        if (res.StatusCode == HttpStatusCode.BadRequest)
        {
            return null;
        }

        if (!res.IsSuccessStatusCode)
        {
            await ThrowIfConflictAsync(res, cancellationToken);
            await EnsureSuccessWithBodyAsync(res, cancellationToken);
        }

        var delta = await res.Content.ReadFromJsonAsync(SharedJson.Info<BoardSyncDelta>(), cancellationToken);
        if (delta is { ProtocolVersion: 0 })
        {
            delta = delta with { ProtocolVersion = BoardProtocolVersion.Current };
        }

        // A newer server speaks a protocol we do not understand; fall back to a full snapshot.
        if (delta is not null && delta.ProtocolVersion != BoardProtocolVersion.Current)
        {
            return null;
        }

        return delta;
    }

    public async Task<BoardSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var res = await Client.GetAsync("api/board", cancellationToken);
            if (!res.IsSuccessStatusCode)
            {
                var hint = res.StatusCode == HttpStatusCode.Unauthorized
                    ? Loc.System[" Sign in again if you were logged out."]
                    : Loc.System[" Is App.Web running? On Android emulator use 10.0.2.2 instead of 127.0.0.1 (set Api:BaseUrl or HABITINATOR_API_BASE_URL)."];
                throw new InvalidOperationException(Loc.System["Board request failed ({0}).{1}", (int)res.StatusCode, hint]);
            }

            BoardSnapshot? snapshot;
            try
            {
                snapshot = await res.Content.ReadFromJsonAsync(SharedJson.Info<BoardSnapshot>(), cancellationToken);
            }
            catch (JsonException)
            {
                throw new InvalidOperationException(
                    "Board response was not valid JSON. Check Api:BaseUrl / HABITINATOR_API_BASE_URL points at the Habitinator API host.");
            }

            if (snapshot is null)
            {
                throw new InvalidOperationException("Empty board response.");
            }

            return snapshot.ProtocolVersion == 0
                ? snapshot with { ProtocolVersion = BoardProtocolVersion.Current }
                : snapshot;
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException(
                Loc.System["Couldn't reach the server."],
                ex);
        }
    }

    public async Task<BoardItem?> GetItemAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        using var res = await Client.GetAsync($"api/board/items/{itemId}", cancellationToken);
        if (res.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        await EnsureSuccessWithBodyAsync(res, cancellationToken);
        return await ReadBoardItemOrNullAsync(res, cancellationToken);
    }

    public async Task<Dictionary<Guid, int>> GetStreakMapAsync(CancellationToken cancellationToken = default)
    {
        long generation;
        lock (_streaksCacheLock)
        {
            if (_cachedStreaks is { } cached && DateTime.UtcNow - _streaksCachedAtUtc < StreaksCacheTtl)
            {
                return cached;
            }

            generation = _streaksCacheGeneration;
        }

        using var res = await Client.GetAsync("api/board/streaks", cancellationToken);
        await EnsureSuccessWithBodyAsync(res, cancellationToken);
        var result = (await res.Content.ReadFromJsonAsync(SharedJson.Info<Dictionary<Guid, int>>(), cancellationToken))
               ?? [];
        lock (_streaksCacheLock)
        {
            if (_streaksCacheGeneration == generation)
            {
                _cachedStreaks = result;
                _streaksCachedAtUtc = DateTime.UtcNow;
            }
        }

        return result;
    }

    public Task<BoardItem> CreateItemAsync(BoardSection section, string title, Guid? itemId = null,
        CancellationToken cancellationToken = default) =>
        CreateItemAsync(section, title, itemId, Guid.Empty, cancellationToken);

    public async Task<BoardItem> CreateItemAsync(
        BoardSection section,
        string title,
        Guid? itemId,
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        using HttpRequestMessage req = new(HttpMethod.Post, $"api/board/{section}")
        {
            Content = JsonContent.Create(new ItemTitleRequest(title, itemId), SharedJson.Info<ItemTitleRequest>())
        };
        AddMutationHeaders(req, operationId, null);
        using var res = await Client.SendAsync(req, cancellationToken);
        await ThrowIfConflictAsync(res, cancellationToken);
        await EnsureSuccessWithBodyAsync(res, cancellationToken);
        var item = await res.Content.ReadFromJsonAsync(SharedJson.Info<BoardItem>(), cancellationToken)
               ?? throw new InvalidOperationException("Server returned an empty create response.");
        NotifyStatsMutated();
        InvalidateStreaksCache();
        return item;
    }

    public Task<BoardItem?> RenameItemAsync(BoardSection section, Guid itemId, string title,
        CancellationToken cancellationToken = default) =>
        RenameItemAsync(section, itemId, title, Guid.Empty, null, cancellationToken);

    public Task<BoardItem?> RenameItemAsync(
        BoardSection section,
        Guid itemId,
        string title,
        Guid operationId,
        DateTimeOffset? expectedServerUpdatedAtUtc,
        CancellationToken cancellationToken = default) =>
        SendBoardItemMutationAsync(
            HttpMethod.Put,
            $"api/board/{section}/{itemId}",
            JsonContent.Create(new ItemTitleRequest(title), SharedJson.Info<ItemTitleRequest>()),
            operationId,
            expectedServerUpdatedAtUtc,
            cancellationToken);

    public Task<bool> DeleteItemAsync(BoardSection section, Guid itemId,
        CancellationToken cancellationToken = default) =>
        DeleteItemAsync(section, itemId, Guid.Empty, null, cancellationToken);

    public async Task<bool> DeleteItemAsync(
        BoardSection section,
        Guid itemId,
        Guid operationId,
        DateTimeOffset? expectedServerUpdatedAtUtc,
        CancellationToken cancellationToken = default)
    {
        using HttpRequestMessage req = new(HttpMethod.Delete, $"api/board/{section}/{itemId}");
        AddMutationHeaders(req, operationId, expectedServerUpdatedAtUtc);
        using var res = await Client.SendAsync(req, cancellationToken);
        if (res.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        await ThrowIfConflictAsync(res, cancellationToken);
        await EnsureSuccessWithBodyAsync(res, cancellationToken);
        NotifyStatsMutated();
        InvalidateStreaksCache();
        return true;
    }

    public Task<BoardItem?> ArchiveItemAsync(BoardSection section, Guid itemId, CancellationToken cancellationToken = default) =>
        ArchiveItemAsync(section, itemId, Guid.Empty, null, cancellationToken);

    public Task<BoardItem?> ArchiveItemAsync(
        BoardSection section,
        Guid itemId,
        Guid operationId,
        DateTimeOffset? expectedServerUpdatedAtUtc,
        CancellationToken cancellationToken = default) =>
        SendBoardItemMutationAsync(
            HttpMethod.Post,
            $"api/board/{section}/{itemId}/archive",
            content: null,
            operationId,
            expectedServerUpdatedAtUtc,
            cancellationToken);

    public Task<BoardItem?> UnarchiveItemAsync(BoardSection section, Guid itemId, CancellationToken cancellationToken = default) =>
        UnarchiveItemAsync(section, itemId, Guid.Empty, null, cancellationToken);

    public Task<BoardItem?> UnarchiveItemAsync(
        BoardSection section,
        Guid itemId,
        Guid operationId,
        DateTimeOffset? expectedServerUpdatedAtUtc,
        CancellationToken cancellationToken = default) =>
        SendBoardItemMutationAsync(
            HttpMethod.Post,
            $"api/board/{section}/{itemId}/unarchive",
            content: null,
            operationId,
            expectedServerUpdatedAtUtc,
            cancellationToken);

    public Task<BoardItem?> MoveItemAsync(
        BoardSection section,
        BoardSection targetSection,
        Guid itemId,
        CancellationToken cancellationToken = default) =>
        MoveItemAsync(section, targetSection, itemId, Guid.Empty, null, cancellationToken);

    public Task<BoardItem?> MoveItemAsync(
        BoardSection section,
        BoardSection targetSection,
        Guid itemId,
        Guid operationId,
        DateTimeOffset? expectedServerUpdatedAtUtc,
        CancellationToken cancellationToken = default) =>
        SendBoardItemMutationAsync(
            HttpMethod.Post,
            $"api/board/{section}/{itemId}/move",
            JsonContent.Create(new MoveItemRequest(targetSection), SharedJson.Info<MoveItemRequest>()),
            operationId,
            expectedServerUpdatedAtUtc,
            cancellationToken);

    public async Task<BoardSnapshot> GetArchivedSnapshotAsync(CancellationToken cancellationToken = default)
    {
        using var res = await Client.GetAsync("api/board/archived", cancellationToken);
        await EnsureSuccessWithBodyAsync(res, cancellationToken);
        return await res.Content.ReadFromJsonAsync(SharedJson.Info<BoardSnapshot>(), cancellationToken)
               ?? throw new InvalidOperationException("Server returned an empty snapshot response.");
    }

    public Task<BoardItem?> ToggleItemAsync(BoardSection section, Guid itemId,
        CancellationToken cancellationToken = default) =>
        ToggleItemAsync(section, itemId, Guid.Empty, null, cancellationToken);

    public Task<BoardItem?> ToggleItemAsync(
        BoardSection section,
        Guid itemId,
        Guid operationId,
        DateTimeOffset? expectedServerUpdatedAtUtc,
        CancellationToken cancellationToken = default) =>
        SendBoardItemMutationAsync(
            HttpMethod.Post,
            $"api/board/{section}/{itemId}/toggle",
            content: null,
            operationId,
            expectedServerUpdatedAtUtc,
            cancellationToken);

    public async Task<DailyItem?> CompleteDailyAsync(Guid itemId, CancellationToken cancellationToken = default) =>
        await ToggleItemAsync(BoardSection.Daily, itemId, cancellationToken) as DailyItem;

    public async Task<DailyItem?> CompleteDailyForDateAsync(Guid itemId, DateOnly completedOn,
        CancellationToken cancellationToken = default) =>
        await CompleteDailyForDateAsync(itemId, completedOn, Guid.Empty, null, cancellationToken) as DailyItem;

    public Task<BoardItem?> CompleteDailyForDateAsync(
        Guid itemId,
        DateOnly completedOn,
        Guid operationId,
        DateTimeOffset? expectedServerUpdatedAtUtc,
        CancellationToken cancellationToken = default) =>
        SendBoardItemMutationAsync(
            HttpMethod.Post,
            $"api/board/dailies/{itemId}/complete-for-date",
            JsonContent.Create(new DailyCompleteForDateRequest(completedOn), SharedJson.Info<DailyCompleteForDateRequest>()),
            operationId,
            expectedServerUpdatedAtUtc,
            cancellationToken);

    public async Task<DailyItem?> SkipDailyForDateAsync(Guid itemId, DateOnly skippedOn,
        CancellationToken cancellationToken = default) =>
        await SkipDailyForDateAsync(itemId, skippedOn, Guid.Empty, null, cancellationToken) as DailyItem;

    public Task<BoardItem?> SkipDailyForDateAsync(
        Guid itemId,
        DateOnly skippedOn,
        Guid operationId,
        DateTimeOffset? expectedServerUpdatedAtUtc,
        CancellationToken cancellationToken = default) =>
        SendBoardItemMutationAsync(
            HttpMethod.Post,
            $"api/board/dailies/{itemId}/skip-for-date",
            JsonContent.Create(new DailySkipForDateRequest(skippedOn), SharedJson.Info<DailySkipForDateRequest>()),
            operationId,
            expectedServerUpdatedAtUtc,
            cancellationToken);

    public async Task<DailyItem?> PostponeDailyAsync(Guid itemId, DateOnly until,
        CancellationToken cancellationToken = default) =>
        await PostponeDailyAsync(itemId, until, Guid.Empty, null, cancellationToken) as DailyItem;

    public Task<BoardItem?> PostponeDailyAsync(
        Guid itemId,
        DateOnly until,
        Guid operationId,
        DateTimeOffset? expectedServerUpdatedAtUtc,
        CancellationToken cancellationToken = default) =>
        SendBoardItemMutationAsync(
            HttpMethod.Post,
            $"api/board/dailies/{itemId}/postpone",
            JsonContent.Create(new DailyPostponeRequest(until), SharedJson.Info<DailyPostponeRequest>()),
            operationId,
            expectedServerUpdatedAtUtc,
            cancellationToken);

    public async Task<HabitItem?> IncrementHabitPlusAsync(Guid itemId, CancellationToken cancellationToken = default) =>
        await IncrementHabitPlusAsync(itemId, Guid.Empty, null, cancellationToken) as HabitItem;

    public Task<BoardItem?> IncrementHabitPlusAsync(
        Guid itemId,
        Guid operationId,
        DateTimeOffset? expectedServerUpdatedAtUtc,
        CancellationToken cancellationToken = default) =>
        SendBoardItemMutationAsync(
            HttpMethod.Post,
            $"api/board/habits/{itemId}/increment",
            content: null,
            operationId,
            expectedServerUpdatedAtUtc,
            cancellationToken);

    public async Task<HabitItem?> IncrementHabitMinusAsync(Guid itemId, CancellationToken cancellationToken = default) =>
        await IncrementHabitMinusAsync(itemId, Guid.Empty, null, cancellationToken) as HabitItem;

    public Task<BoardItem?> IncrementHabitMinusAsync(
        Guid itemId,
        Guid operationId,
        DateTimeOffset? expectedServerUpdatedAtUtc,
        CancellationToken cancellationToken = default) =>
        SendBoardItemMutationAsync(
            HttpMethod.Post,
            $"api/board/habits/{itemId}/decrement",
            content: null,
            operationId,
            expectedServerUpdatedAtUtc,
            cancellationToken);

    public Task<BoardItem?> UpdateHabitAsync(
        Guid itemId,
        UpdateHabitArgs args,
        CancellationToken cancellationToken = default) =>
        UpdateHabitAsync(
            itemId,
            args,
            Guid.Empty,
            null,
            cancellationToken);

    public Task<BoardItem?> UpdateHabitAsync(
        Guid itemId,
        UpdateHabitArgs args,
        Guid operationId,
        DateTimeOffset? expectedServerUpdatedAtUtc,
        CancellationToken cancellationToken = default)
    {
        HabitUpdateRequest body = new(
            args.Title,
            args.Notes,
            args.Tags,
            args.TrackPlus,
            args.TrackMinus,
            args.ResetPeriod,
            args.Counter,
            args.NegativeCounter,
            args.ChecklistJson,
            args.SortOrder,
            args.TargetCount,
            HabitSchedule.Normalize(args.Weekdays),
            args.Priority);
        return SendBoardItemMutationAsync(
            HttpMethod.Put,
            $"api/board/habits/{itemId}",
            JsonContent.Create(body, SharedJson.Info<HabitUpdateRequest>()),
            operationId,
            expectedServerUpdatedAtUtc,
            cancellationToken);
    }

    public Task<BoardItem?> UpdateTodoAsync(
        Guid itemId,
        UpdateTodoArgs args,
        CancellationToken cancellationToken = default) =>
        UpdateTodoAsync(
            itemId,
            args,
            Guid.Empty,
            null,
            cancellationToken);

    public Task<BoardItem?> UpdateTodoAsync(
        Guid itemId,
        UpdateTodoArgs args,
        Guid operationId,
        DateTimeOffset? expectedServerUpdatedAtUtc,
        CancellationToken cancellationToken = default)
    {
        TodoUpdateRequest body = new(
            args.Title,
            args.Notes,
            args.Tags,
            args.ChecklistJson,
            args.DueDate,
            args.SortOrder,
            args.Repeat,
            args.RepeatInterval,
            args.RepeatEndDate,
            args.RepeatAnchorDay,
            args.Priority);
        return SendBoardItemMutationAsync(
            HttpMethod.Put,
            $"api/board/todos/{itemId}",
            JsonContent.Create(body, SharedJson.Info<TodoUpdateRequest>()),
            operationId,
            expectedServerUpdatedAtUtc,
            cancellationToken);
    }

    public Task<BoardItem?> UpdateDailyAsync(
        Guid itemId,
        UpdateDailyArgs args,
        CancellationToken cancellationToken = default) =>
        UpdateDailyAsync(
            itemId,
            args,
            Guid.Empty,
            null,
            cancellationToken);

    public Task<BoardItem?> UpdateDailyAsync(
        Guid itemId,
        UpdateDailyArgs args,
        Guid operationId,
        DateTimeOffset? expectedServerUpdatedAtUtc,
        CancellationToken cancellationToken = default)
    {
        DailyUpdateRequest body = new(
            args.Title,
            args.Notes,
            args.Tags,
            args.StartDate,
            args.Repeat,
            args.RepeatInterval,
            args.ChecklistJson,
            args.Counter,
            args.SortOrder,
            args.Weekdays,
            args.Priority,
            args.RestoreOccurrenceState,
            args.PostponedUntil,
            args.PostponedFrom,
            args.SkippedOn);
        return SendBoardItemMutationAsync(
            HttpMethod.Put,
            $"api/board/dailies/{itemId}",
            JsonContent.Create(body, SharedJson.Info<DailyUpdateRequest>()),
            operationId,
            expectedServerUpdatedAtUtc,
            cancellationToken);
    }

    public async Task<int> DeleteItemsAsync(
        IReadOnlyList<BulkItemRef> items,
        CancellationToken cancellationToken = default)
    {
        if (items.Count == 0)
        {
            return 0;
        }

        var body = new BulkItemIdsRequest([.. items.Select(i => i.Id)]);
        using HttpRequestMessage req = new(HttpMethod.Post, "api/board/bulk-delete")
        {
            Content = JsonContent.Create(body, SharedJson.Info<BulkItemIdsRequest>())
        };
        using var res = await Client.SendAsync(req, cancellationToken);
        await EnsureSuccessWithBodyAsync(res, cancellationToken);
        var payload = await res.Content.ReadFromJsonAsync(SharedJson.Info<BulkDeleteResponse>(), cancellationToken);
        NotifyStatsMutated();
        InvalidateStreaksCache();
        return payload?.DeletedCount ?? 0;
    }

    public Task<IReadOnlyList<BoardItem>> ArchiveItemsAsync(
        IReadOnlyList<BulkItemRef> items,
        CancellationToken cancellationToken = default) =>
        items.Count == 0
            ? Task.FromResult<IReadOnlyList<BoardItem>>([])
            : SendBulkItemsPostAsync(
                "api/board/bulk-archive",
                JsonContent.Create(new BulkItemIdsRequest([.. items.Select(i => i.Id)]), SharedJson.Info<BulkItemIdsRequest>()),
                cancellationToken);

    public Task<IReadOnlyList<BoardItem>> MoveItemsAsync(
        IReadOnlyList<BulkItemRef> items,
        BoardSection targetSection,
        CancellationToken cancellationToken = default) =>
        items.Count == 0
            ? Task.FromResult<IReadOnlyList<BoardItem>>([])
            : SendBulkItemsPostAsync(
                "api/board/bulk-move",
                JsonContent.Create(new BulkMoveItemsRequest([.. items.Select(i => i.Id)], targetSection), SharedJson.Info<BulkMoveItemsRequest>()),
                cancellationToken);

    public Task<IReadOnlyList<BoardItem>> BulkUpdateTagsAsync(
        IReadOnlyList<BulkItemTagUpdate> updates,
        CancellationToken cancellationToken = default) =>
        updates.Count == 0
            ? Task.FromResult<IReadOnlyList<BoardItem>>([])
            : SendBulkItemsPostAsync(
                "api/board/bulk-tags",
                JsonContent.Create(
                    new BulkUpdateTagsRequest([.. updates.Select(u => new BulkTagEntry(u.ItemId, u.Tags))]),
                    SharedJson.Info<BulkUpdateTagsRequest>()),
                cancellationToken);

    public Task<IReadOnlyList<BoardItem>> BulkUpdateTodoDueDatesAsync(
        IReadOnlyList<TodoItem> items,
        DateOnly? dueDate,
        CancellationToken cancellationToken = default) =>
        items.Count == 0
            ? Task.FromResult<IReadOnlyList<BoardItem>>([])
            : SendBulkItemsPostAsync(
                "api/board/bulk-due-date",
                JsonContent.Create(new BulkTodoDueDateRequest([.. items.Select(i => i.Id)], dueDate), SharedJson.Info<BulkTodoDueDateRequest>()),
                cancellationToken);

    private async Task<IReadOnlyList<BoardItem>> SendBulkItemsPostAsync(
        string uri,
        HttpContent content,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage req = new(HttpMethod.Post, uri) { Content = content };
        using var res = await Client.SendAsync(req, cancellationToken);
        await EnsureSuccessWithBodyAsync(res, cancellationToken);
        var updated = await res.Content.ReadFromJsonAsync(SharedJson.Info<List<BoardItem>>(), cancellationToken) ?? [];
        if (updated.Count > 0)
        {
            NotifyStatsMutated();
            InvalidateStreaksCache();
        }

        return updated;
    }

    /// <summary>
    ///     Fails with the server's response body included, so client logs and the stuck-sync hint show
    ///     the server-side exception instead of only the status code.
    /// </summary>
    private static async Task EnsureSuccessWithBodyAsync(HttpResponseMessage res, CancellationToken cancellationToken)
    {
        if (res.IsSuccessStatusCode)
        {
            return;
        }

        string body;
        try
        {
            body = await res.Content.ReadAsStringAsync(cancellationToken);
        }
        catch
        {
            body = string.Empty;
        }

        if (body.Length > 2000)
        {
            body = body[..2000];
        }

        throw new HttpRequestException(
            $"Board API returned {(int)res.StatusCode} {res.ReasonPhrase}. Response body: {body}",
            inner: null,
            res.StatusCode);
    }

    /// <summary>
    ///     Sends a mutation that answers with the updated item, or 404, and
    ///     invalidates the statistics and streak caches when the server accepted it.
    /// </summary>
    private async Task<BoardItem?> SendBoardItemMutationAsync(
        HttpMethod method,
        string uri,
        HttpContent? content,
        Guid operationId,
        DateTimeOffset? expectedServerUpdatedAtUtc,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage req = new(method, uri) { Content = content };
        AddMutationHeaders(req, operationId, expectedServerUpdatedAtUtc);
        using var res = await Client.SendAsync(req, cancellationToken);
        var item = await ReadBoardItemOrNullAsync(res, cancellationToken);
        if (item is not null)
        {
            NotifyStatsMutated();
            InvalidateStreaksCache();
        }

        return item;
    }

    private static async Task<BoardItem?> ReadBoardItemOrNullAsync(HttpResponseMessage res,
        CancellationToken cancellationToken)
    {
        if (res.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        await ThrowIfConflictAsync(res, cancellationToken);
        await EnsureSuccessWithBodyAsync(res, cancellationToken);
        return await res.Content.ReadFromJsonAsync(SharedJson.Info<BoardItem>(), cancellationToken);
    }
}
