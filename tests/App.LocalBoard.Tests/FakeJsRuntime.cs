using System.Text.Json;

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
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = SharedJsonSerializerContext.Default
    };

    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, BoardLocalRow> _items = [];
    private readonly Dictionary<Guid, BoardOutboxEntry> _outbox = [];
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
            case "habBoardStore.clear":
                Clear();
                break;
            case "habBoardStore.load":
                result = Load();
                break;
            default:
                break;
        }

        return ValueTask.FromResult((TValue)result!);
    }

    private void ApplySave(string raw)
    {
        if (FailNextSave)
        {
            FailNextSave = false;
            throw new InvalidOperationException("Simulated IndexedDB write failure.");
        }

        var payload = JsonSerializer.Deserialize<BoardLocalPersist>(raw, Options)
            ?? throw new InvalidOperationException("The save payload did not parse.");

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
            return JsonSerializer.Serialize(state, Options);
        }
    }
}
