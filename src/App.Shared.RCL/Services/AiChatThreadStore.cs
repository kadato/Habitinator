using System.Text.Json;
using System.Text.Json.Serialization;

using App.Shared.RCL.Models;

using Microsoft.JSInterop;

namespace App.Shared.RCL.Services;

/// <summary>One message in a chat, plus the board tools it ran and whether their details are open.</summary>
public sealed class AiChatEntry
{
    public AiChatMessage Message { get; set; } = new();

    public List<AiToolExecution> Tools { get; set; } = [];

    public bool ShowDetails { get; set; }
}

/// <summary>A stored chat thread. Title and update time drive the thread menu and restore order.</summary>
public sealed class AiChatThread
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Title { get; set; } = Loc.Ai["New chat"];

    public List<AiChatEntry> Entries { get; set; } = [];

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>A quick-prompt pill shown on an empty thread.</summary>
public sealed record AiChatQuickPrompt(string Label, string Prompt, string Icon);

/// <summary>A board item matched by an <c>@</c> mention in the composer.</summary>
public sealed record AiChatMention(string Title, string Section);

/// <summary>A board item the assistant suggested and the reader can create in one click.</summary>
public sealed record AiChatSuggestedItem(BoardSection Section, string Title);

/// <summary>
///     Owns the chat threads, the active thread, and the browser storage format. The drawer and
///     its child components read state from here. The drawer calls the mutations and persists.
/// </summary>
public sealed class AiChatThreadStore(IJSRuntime js)
{
    private const int MaxThreads = 20;
    private const int MaxEntriesPerThread = 100;
    private const int MaxToolsPerEntry = 20;
    private const int MaxToolTextLength = 4_000;
    private const int MaxStorageCharacters = 400_000;

    private readonly List<AiChatThread> _threads = [];

    public IReadOnlyList<AiChatThread> Threads => _threads;

    public string ActiveThreadId { get; set; } = string.Empty;

    public AiChatThread? ActiveThread => _threads.FirstOrDefault(t => t.Id == ActiveThreadId);

    public IReadOnlyList<AiChatEntry> ActiveEntries => ActiveThread?.Entries ?? [];

    /// <summary>Id of the greeting thread created for an empty state. Boot restore removes it after stored threads load.</summary>
    public string? BootGreetingId { get; set; }

    /// <summary>True after the store reads stored threads from the interactive runtime.</summary>
    public bool Restored { get; set; }

    public void Reset()
    {
        _threads.Clear();
        ActiveThreadId = string.Empty;
        BootGreetingId = null;
        Restored = false;
    }

    /// <summary>Creates the greeting thread when the store is empty and makes sure the active id points at a real thread.</summary>
    public AiChatThread EnsureThread(string? model)
    {
        if (_threads.Count == 0)
        {
            var thread = new AiChatThread
            {
                Title = Loc.Ai["New chat"],
                Entries =
                [
                    new AiChatEntry { Message = AiChatMessage.Assistant(Loc.Ai["Hi! I can help plan, break down tasks, and coach habits. What do you want to work on?"], model) }
                ]
            };
            _threads.Add(thread);
            ActiveThreadId = thread.Id;
            BootGreetingId ??= thread.Id;
        }
        else if (string.IsNullOrEmpty(ActiveThreadId) || _threads.All(t => t.Id != ActiveThreadId))
        {
            ActiveThreadId = _threads[0].Id;
        }

        return ActiveThread!;
    }

    /// <summary>Reads stored threads. Returns false when storage is unreachable so the caller can retry later. Skips threads that are already loaded.</summary>
    public async Task<bool> LoadAsync(string storageKey, CancellationToken cancellationToken = default)
    {
        try
        {
            var json = await js.InvokeAsync<string?>("localStorage.getItem", cancellationToken, new object?[] { storageKey });
            if (!string.IsNullOrWhiteSpace(json))
            {
                var stored = await Task.Run(() => JsonSerializer.Deserialize(json, AiChatStorageJsonContext.Default.ListStoredThread), cancellationToken);
                if (stored is not null)
                {
                    var knownIds = _threads.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
                    foreach (var s in stored.Take(MaxThreads))
                    {
                        if (knownIds.Contains(s.Id ?? string.Empty))
                        {
                            continue;
                        }
                        var entries = ToEntries(s);
                        if (entries.Count == 0)
                        {
                            continue;
                        }
                        _threads.Add(new AiChatThread { Id = s.Id ?? Guid.NewGuid().ToString("N"), Title = s.Title ?? "Chat", Entries = entries, UpdatedAt = s.UpdatedAt });
                    }
                }
            }
            return true;
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or OperationCanceledException or InvalidOperationException or JsonException)
        {
            // Ignore load failures. Chat stays usable without local history.
            return false;
        }
    }

    /// <summary>
    /// Server prerendering has no local storage, so the first load always starts with the
    /// greeting. Once the interactive runtime takes over, this pulls stored threads in and
    /// resumes the most recent one. Returns true when the greeting was replaced and the caller
    /// must repaint.
    /// </summary>
    public async Task<bool> RestoreAfterBootAsync(string storageKey, CancellationToken cancellationToken = default)
    {
        var greeting = BootGreetingId is null
            ? null
            : _threads.FirstOrDefault(t => t.Id == BootGreetingId && t.Entries.Count == 1);
        if (!await LoadAsync(storageKey, cancellationToken))
        {
            return false;
        }
        Restored = true;
        if (greeting is null || _threads.Count <= 1)
        {
            return false;
        }

        _threads.Remove(greeting);
        var newest = _threads.MaxBy(t => t.UpdatedAt);
        if (newest is not null)
        {
            ActiveThreadId = newest.Id;
        }
        return true;
    }

    /// <summary>
    ///     Reads the entry list, or the message-only list written before tool cards were stored.
    ///     A tool card keeps its confirmation token, so a pending archive survives a reload until
    ///     the short-lived token expires.
    /// </summary>
    private static List<AiChatEntry> ToEntries(StoredThread stored)
    {
        if (stored.Entries is { Count: > 0 } entries)
        {
            return entries
                .Take(MaxEntriesPerThread)
                .Where(entry => entry.Message is not null)
                .Select(entry => new AiChatEntry
                {
                    Message = entry.Message!,
                    Tools = entry.Tools?.Take(MaxToolsPerEntry).ToList() ?? [],
                    ShowDetails = entry.ShowDetails
                })
                .ToList();
        }

        return stored.Messages?.Take(MaxEntriesPerThread).Select(message => new AiChatEntry { Message = message }).ToList() ?? [];
    }

    /// <summary>
    ///     Copies a tool result for storage. A read tool can return a whole board snapshot, so
    ///     long text is cut instead of pushing the thread past the storage cap.
    /// </summary>
    private static AiToolExecution ToStoredTool(AiToolExecution tool) => new()
    {
        ToolName = tool.ToolName,
        Arguments = Truncate(tool.Arguments),
        Result = Truncate(tool.Result),
        IsSuccess = tool.IsSuccess,
        ConfirmationToken = tool.ConfirmationToken,
        ConfirmationPrompt = tool.ConfirmationPrompt
    };

    private static string Truncate(string text) =>
        text.Length <= MaxToolTextLength ? text : text[..MaxToolTextLength] + "…";

    public async Task PersistAsync(string storageKey, CancellationToken cancellationToken = default)
    {
        try
        {
            var stored = _threads.Take(MaxThreads).Select(t => new StoredThread
            {
                Id = t.Id,
                Title = t.Title,
                UpdatedAt = t.UpdatedAt,
                Entries = t.Entries.Take(MaxEntriesPerThread).Select(e => new StoredEntry
                {
                    Message = e.Message,
                    Tools = e.Tools.Count > 0 ? e.Tools.Take(MaxToolsPerEntry).Select(ToStoredTool).ToList() : null,
                    ShowDetails = e.ShowDetails
                }).ToList()
            }).ToList();
            var json = await Task.Run(() => SerializeFittingHistory(stored, ActiveThreadId), cancellationToken);
            if (json is not null)
            {
                await js.InvokeVoidAsync("localStorage.setItem", cancellationToken, new object?[] { storageKey, json });
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or OperationCanceledException or InvalidOperationException or JsonException)
        {
            // Ignore persist failures. Chat stays usable without local history.
        }
    }

    /// <summary>Serializes the history within the storage cap, dropping older threads and entries first.</summary>
    private static string? SerializeFittingHistory(List<StoredThread> stored, string activeThreadId)
    {
        var json = JsonSerializer.Serialize(stored, AiChatStorageJsonContext.Default.ListStoredThread);
        if (json.Length < MaxStorageCharacters)
        {
            return json;
        }

        if (stored.Count == 0)
        {
            return null;
        }

        var protectedId = stored.Any(t => t.Id == activeThreadId)
            ? activeThreadId
            : stored.OrderByDescending(t => t.UpdatedAt).First().Id;
        while (json.Length >= MaxStorageCharacters)
        {
            var oldest = stored
                .Where(t => t.Id != protectedId)
                .OrderBy(t => t.UpdatedAt)
                .FirstOrDefault();
            if (oldest is null)
            {
                break;
            }

            stored.Remove(oldest);
            json = JsonSerializer.Serialize(stored, AiChatStorageJsonContext.Default.ListStoredThread);
        }

        if (json.Length < MaxStorageCharacters)
        {
            return json;
        }

        var kept = stored.First(t => t.Id == protectedId);
        var entries = kept.Entries;
        if (entries is not { Count: > 1 })
        {
            return null;
        }

        string? fit = null;
        List<StoredEntry>? fitEntries = null;
        var low = 1;
        var high = entries.Count - 1;
        while (low <= high)
        {
            var keep = (low + high) / 2;
            kept.Entries = entries.GetRange(entries.Count - keep, keep);
            var candidate = JsonSerializer.Serialize(stored, AiChatStorageJsonContext.Default.ListStoredThread);
            if (candidate.Length < MaxStorageCharacters)
            {
                fit = candidate;
                fitEntries = kept.Entries;
                low = keep + 1;
            }
            else
            {
                high = keep - 1;
            }
        }

        if (fit is null || fitEntries is null)
        {
            return null;
        }

        kept.Entries = fitEntries;
        return fit;
    }

    public AiChatThread NewThread(string? model)
    {
        var thread = new AiChatThread
        {
            Title = $"Chat {_threads.Count + 1}",
            Entries =
            [
                new AiChatEntry { Message = AiChatMessage.Assistant(Loc.Ai["New chat started. How can I help you today?"], model) }
            ]
        };
        _threads.Insert(0, thread);
        ActiveThreadId = thread.Id;
        while (_threads.Count > MaxThreads)
        {
            _threads.RemoveAt(_threads.Count - 1);
        }
        return thread;
    }

    public bool SwitchThread(string id)
    {
        if (_threads.All(t => t.Id != id))
        {
            return false;
        }

        ActiveThreadId = id;
        return true;
    }

    public bool DeleteThread(string id)
    {
        if (_threads.Count <= 1)
        {
            return false;
        }

        var thread = _threads.FirstOrDefault(t => t.Id == id);
        if (thread is null)
        {
            return false;
        }

        _threads.Remove(thread);
        if (ActiveThreadId == id)
        {
            ActiveThreadId = _threads[0].Id;
        }
        return true;
    }

    public void ClearActive(string? model)
    {
        var thread = ActiveThread;
        if (thread is null)
        {
            return;
        }

        thread.Entries.Clear();
        thread.Entries.Add(new AiChatEntry { Message = AiChatMessage.Assistant(Loc.Ai["Chat history cleared. How can I help you today?"], model) });
        thread.UpdatedAt = DateTime.UtcNow;
    }

    internal sealed class StoredThread
    {
        public string? Id { get; set; }
        public string? Title { get; set; }
        public DateTime UpdatedAt { get; set; }

        /// <summary>Written by versions before tool cards were stored. Read when <see cref="Entries" /> is absent.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<AiChatMessage>? Messages { get; set; }

        public List<StoredEntry>? Entries { get; set; }
    }

    internal sealed class StoredEntry
    {
        public AiChatMessage? Message { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<AiToolExecution>? Tools { get; set; }

        public bool ShowDetails { get; set; }
    }
}

/// <summary>Thread storage keeps its original PascalCase shape. Reads are case-insensitive.</summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(List<AiChatThreadStore.StoredThread>))]
internal partial class AiChatStorageJsonContext : JsonSerializerContext
{
}
