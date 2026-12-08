using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;

using Microsoft.JSInterop;

namespace App.LocalBoard.Tests;

/// <summary>
///     Simulates the IndexedDB v2 stores. Rows live under their ids, and each save applies only
///     the changed rows. Also exposes the last payload so tests can check the dirty set.
/// </summary>
internal sealed class FakeJsRuntime : IJSRuntime
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, BoardLocalRow> _items = [];
    private readonly Dictionary<Guid, BoardOutboxEntry> _outbox = [];
    private readonly Dictionary<string, List<string>> _activity = [with(StringComparer.Ordinal)];
    private BoardStoreMeta _meta = new();

    public int SaveCount { get; private set; }

    public BoardLocalPersist? LastPayload { get; private set; }

    public bool FailNextSave { get; set; }

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
        InvokeAsync<TValue>(identifier, CancellationToken.None, args);

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
    {
        cancellationToken.ThrowIfCancellationRequested();

        object? result = null;
        switch (identifier)
        {
            case "habBoardStore.save" when args is { Length: > 0 } && args[0] is string raw:
                ApplySave(raw);
                break;
            case "habBoardStore.saveParts" when args is { Length: >= 10 }:
                ApplySaveParts(args);
                break;
            case "habBoardStore.clear":
                Clear();
                break;
            case "habBoardStore.load":
                result = Load();
                break;
            case "habBoardStore.loadParts":
                result = LoadParts();
                break;
            case "habitinatorLoadScript":
                break;
            case "habActivityStore.append" when args is { Length: > 1 } && args[0] is string userKey && args[1] is string json:
                lock (_gate)
                {
                    if (!_activity.TryGetValue(userKey, out var list))
                    {
                        list = [];
                        _activity[userKey] = list;
                    }

                    list.Add(json);
                }
                break;
            case "habActivityStore.appendMany" when args is { Length: > 1 } && args[0] is string batchUserKey && args[1] is string batchJson:
                var batch = SharedJson.Deserialize<List<UserActivityEventRecord>>(batchJson) ?? [];
                lock (_gate)
                {
                    if (!_activity.TryGetValue(batchUserKey, out var list))
                    {
                        list = [];
                        _activity[batchUserKey] = list;
                    }

                    foreach (var record in batch)
                    {
                        list.Add(SharedJson.Serialize(record));
                    }
                }
                break;
            case "habActivityStore.readAll" when args is { Length: > 0 } && args[0] is string readUserKey:
                lock (_gate)
                {
                    result = _activity.TryGetValue(readUserKey, out var list) ? list.ToArray() : [];
                }
                break;
            case "habActivityStore.readRange" when args is { Length: > 2 }
                && args[0] is string rangeUserKey
                && args[1] is long fromMs
                && args[2] is long toMs:
                lock (_gate)
                {
                    result = _activity.TryGetValue(rangeUserKey, out var rangeList)
                        ? rangeList.Where(json =>
                        {
                            var record = SharedJson.Deserialize<UserActivityEventRecord>(json);
                            var ms = record.OccurredAtUtc.ToUnixTimeMilliseconds();
                            return ms >= fromMs && ms < toMs;
                        }).ToArray()
                        : [];
                }
                break;
            case "habActivityStore.pruneBefore" when args is { Length: > 1 }
                && args[0] is string pruneUserKey
                && args[1] is long cutoffMs:
                lock (_gate)
                {
                    if (_activity.TryGetValue(pruneUserKey, out var pruneList))
                    {
                        pruneList.RemoveAll(json =>
                            SharedJson.Deserialize<UserActivityEventRecord>(json).OccurredAtUtc.ToUnixTimeMilliseconds() < cutoffMs);
                    }
                }
                break;
            case "habActivityStore.clear" when args is { Length: > 0 } && args[0] is string clearUserKey:
                lock (_gate)
                {
                    _activity.Remove(clearUserKey);
                }
                break;
            default:
                break;
        }

        return ValueTask.FromResult((TValue)result!);
    }

    private void ApplySave(string raw)
    {
        var payload = SharedJson.Deserialize<BoardLocalPersist>(raw)
            ?? throw new InvalidOperationException("The save payload did not parse.");

        ApplyPersist(payload);
    }

    private void ApplySaveParts(object?[] args)
    {
        var clearAll = args[0] is true;
        var replaceItems = args[1] is true;
        var deletedItemIds = ((args[2] as string[]) ?? []).Select(Guid.Parse).ToList();
        var itemJsons = (args[4] as string[]) ?? [];
        var items = itemJsons
            .Select(json => SharedJson.Deserialize<BoardLocalRow>(json)
                            ?? throw new InvalidOperationException("Item row did not parse."))
            .ToList();
        var replaceOutbox = args[5] is true;
        var deletedOutboxIds = ((args[6] as string[]) ?? []).Select(Guid.Parse).ToList();
        var outboxJsons = (args[8] as string[]) ?? [];
        var outbox = outboxJsons
            .Select(json => SharedJson.Deserialize<BoardOutboxEntry>(json)
                            ?? throw new InvalidOperationException("Outbox entry did not parse."))
            .ToList();
        var meta = args[9] is string metaJson && metaJson.Length > 0
            ? SharedJson.Deserialize<BoardStoreMeta>(metaJson)
            : null;

        ApplyPersist(new BoardLocalPersist(
            clearAll,
            replaceItems,
            items,
            deletedItemIds,
            replaceOutbox,
            outbox,
            deletedOutboxIds,
            meta));
    }

    private void ApplyPersist(BoardLocalPersist payload)
    {
        if (FailNextSave)
        {
            FailNextSave = false;
            throw new InvalidOperationException("Simulated IndexedDB write failure.");
        }

        lock (_gate)
        {
            SaveCount++;
            LastPayload = payload;

            if (payload.ClearAll)
            {
                _items.Clear();
                _outbox.Clear();
                _meta = new BoardStoreMeta();
            }

            if (payload.ReplaceItems)
            {
                _items.Clear();
            }

            foreach (var id in payload.DeletedItemIds ?? [])
            {
                _items.Remove(id);
            }

            foreach (var row in payload.Items ?? [])
            {
                _items[row.Id] = row;
            }

            if (payload.ReplaceOutbox)
            {
                _outbox.Clear();
            }

            foreach (var id in payload.DeletedOutboxIds ?? [])
            {
                _outbox.Remove(id);
            }

            foreach (var entry in payload.Outbox ?? [])
            {
                _outbox[entry.OperationId] = entry;
            }

            if (payload.Meta is { } meta)
            {
                _meta = new BoardStoreMeta
                {
                    BoundUserKey = meta.BoundUserKey,
                    LastSyncCursorUtc = meta.LastSyncCursorUtc,
                    LastFullMirrorUtc = meta.LastFullMirrorUtc
                };
            }
        }
    }

    private void Clear()
    {
        lock (_gate)
        {
            _items.Clear();
            _outbox.Clear();
            _meta = new BoardStoreMeta();
        }
    }

    private string? Load()
    {
        lock (_gate)
        {
            if (_items.Count == 0 && _outbox.Count == 0 && _meta.BoundUserKey is null)
            {
                return null;
            }

            var state = new BoardLocalState(
                _items.Values.ToList(),
                _outbox.Values.ToList(),
                _meta);
            return SharedJson.Serialize(state);
        }
    }

    private BoardLocalLoadParts LoadParts()
    {
        lock (_gate)
        {
            return new BoardLocalLoadParts(
                _items.Values.Select(SharedJson.Serialize).ToList(),
                _outbox.Values.Select(SharedJson.Serialize).ToList(),
                SharedJson.Serialize(new BoardStoreMeta
                {
                    BoundUserKey = _meta.BoundUserKey,
                    LastSyncCursorUtc = _meta.LastSyncCursorUtc,
                    LastFullMirrorUtc = _meta.LastFullMirrorUtc
                }));
        }
    }
}
