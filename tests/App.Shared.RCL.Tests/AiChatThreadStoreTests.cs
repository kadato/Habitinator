using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using FluentAssertions;

using Microsoft.JSInterop;

namespace App.Shared.RCL.Tests;

public sealed class AiChatThreadStoreTests
{
    private const string StorageKey = "habitinator-ai-threads:test@example.com";

    private readonly FakeJsRuntime _js = new();

    [Fact]
    public async Task Load_reads_stored_threads_and_does_not_duplicate_them()
    {
        _js.Storage[StorageKey] = StoredJson(
            ("old-thread", "Old", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), 1),
            ("new-thread", "New", new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), 1));
        var store = new AiChatThreadStore(_js);

        (await store.LoadAsync(StorageKey)).Should().BeTrue();
        store.Threads.Should().HaveCount(2);
        store.Threads.Select(t => t.Id).Should().ContainInOrder("old-thread", "new-thread");

        (await store.LoadAsync(StorageKey)).Should().BeTrue();
        store.Threads.Should().HaveCount(2, "a second load skips ids that are already in memory");
    }

    [Fact]
    public async Task Load_returns_false_and_keeps_the_greeting_when_storage_throws()
    {
        _js.FailReads = true;
        var store = new AiChatThreadStore(_js);
        store.EnsureThread("model");

        (await store.LoadAsync(StorageKey)).Should().BeFalse();

        store.Restored.Should().BeFalse();
        store.Threads.Should().ContainSingle();
        store.ActiveEntries.Should().ContainSingle();
        store.ActiveEntries[0].Message.Content.Should().Contain("Hi! I can help plan");
    }

    [Fact]
    public async Task Load_caps_threads_at_twenty_and_messages_at_one_hundred()
    {
        var threads = Enumerable.Range(0, 25)
            .Select(i => ($"thread-{i}", $"Thread {i}", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(i), 150))
            .ToArray();
        _js.Storage[StorageKey] = StoredJson(threads);
        var store = new AiChatThreadStore(_js);

        (await store.LoadAsync(StorageKey)).Should().BeTrue();

        store.Threads.Should().HaveCount(20, "the store keeps at most 20 threads");
        store.Threads.Should().OnlyContain(t => t.Entries.Count == 100);
    }

    [Fact]
    public async Task Restore_replaces_the_boot_greeting_and_reports_a_repaint()
    {
        _js.Storage[StorageKey] = StoredJson(
            ("old-thread", "Old", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), 1),
            ("new-thread", "New", new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), 1));
        var store = new AiChatThreadStore(_js);
        store.EnsureThread("model");

        var repaint = await store.RestoreAfterBootAsync(StorageKey);

        repaint.Should().BeTrue("the prerender greeting was replaced");
        store.Restored.Should().BeTrue();
        store.Threads.Should().HaveCount(2);
        store.ActiveThreadId.Should().Be("new-thread");
        store.BootGreetingId.Should().NotBe(store.ActiveThreadId);
    }

    [Fact]
    public async Task Restore_reports_no_repaint_when_storage_is_unreachable()
    {
        _js.FailReads = true;
        var store = new AiChatThreadStore(_js);
        store.EnsureThread("model");

        var repaint = await store.RestoreAfterBootAsync(StorageKey);

        repaint.Should().BeFalse();
        store.Restored.Should().BeFalse();
        store.Threads.Should().ContainSingle();
        store.ActiveEntries[0].Message.Content.Should().Contain("Hi! I can help plan");
    }

    [Fact]
    public async Task Persist_writes_titles_messages_and_timestamps()
    {
        var store = new AiChatThreadStore(_js);
        var thread = store.EnsureThread("model");
        thread.Entries.Add(new AiChatEntry { Message = AiChatMessage.User("hello") });
        thread.Title = "Greeting";

        await store.PersistAsync(StorageKey);

        _js.Storage.Should().ContainKey(StorageKey);
        var json = _js.Storage[StorageKey]!;
        json.Should().Contain("\"Title\":\"Greeting\"");
        json.Should().Contain("\"Content\":\"hello\"");
        json.Should().Contain("\"Role\":\"assistant\"");
    }

    [Fact]
    public async Task Persist_then_load_round_trips_threads()
    {
        var store = new AiChatThreadStore(_js);
        var thread = store.EnsureThread("model");
        thread.Title = "Round trip";
        thread.Entries.Add(new AiChatEntry { Message = AiChatMessage.User("hello") });
        await store.PersistAsync(StorageKey);

        var reloaded = new AiChatThreadStore(_js);
        (await reloaded.LoadAsync(StorageKey)).Should().BeTrue();
        reloaded.Threads.Should().ContainSingle();
        reloaded.EnsureThread("model");

        reloaded.ActiveThread!.Title.Should().Be("Round trip");
        reloaded.ActiveEntries.Should().HaveCount(2);
        reloaded.ActiveEntries[1].Message.Content.Should().Be("hello");
    }

    [Fact]
    public async Task Persist_then_load_restores_tool_cards_and_the_details_toggle()
    {
        var store = new AiChatThreadStore(_js);
        var thread = store.EnsureThread("model");
        thread.Entries.Add(new AiChatEntry
        {
            Message = AiChatMessage.Assistant("Confirm the archive."),
            ShowDetails = true,
            Tools =
            [
                new AiToolExecution
                {
                    ToolName = "bulk_archive",
                    Arguments = "{\"itemIds\":[\"a\"]}",
                    Result = "Confirmation required: archiving 6 items has not happened.",
                    IsSuccess = true,
                    ConfirmationToken = "signed-token",
                    ConfirmationPrompt = "Archive 6 items?"
                }
            ]
        });

        await store.PersistAsync(StorageKey);

        var json = _js.Storage[StorageKey]!;
        json.Should().Contain("\"ToolName\":\"bulk_archive\"");
        json.Should().Contain("\"ConfirmationToken\":\"signed-token\"");
        json.Should().NotContain("\"Messages\"");

        var reloaded = new AiChatThreadStore(_js);
        (await reloaded.LoadAsync(StorageKey)).Should().BeTrue();
        reloaded.EnsureThread("model");
        reloaded.ActiveEntries.Should().HaveCount(2);
        var entry = reloaded.ActiveEntries[1];
        entry.ShowDetails.Should().BeTrue();
        entry.Tools.Should().ContainSingle();
        entry.Tools[0].ConfirmationToken.Should().Be("signed-token");
        entry.Tools[0].ConfirmationPrompt.Should().Be("Archive 6 items?");
    }

    [Fact]
    public async Task Load_reads_the_legacy_message_only_shape()
    {
        _js.Storage[StorageKey] = StoredJson(
            ("old-thread", "Old", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), 2));
        var store = new AiChatThreadStore(_js);

        (await store.LoadAsync(StorageKey)).Should().BeTrue();
        store.EnsureThread("model");

        store.ActiveEntries.Should().HaveCount(2);
        var entry = store.ActiveEntries[0];
        entry.Message.Content.Should().Be("question 0");
        entry.Tools.Should().BeEmpty();
        entry.ShowDetails.Should().BeFalse();
    }

    [Fact]
    public async Task Persist_keeps_at_most_twenty_tools_per_entry()
    {
        var store = new AiChatThreadStore(_js);
        var thread = store.EnsureThread("model");
        thread.Entries[0].Tools = Enumerable.Range(0, 25)
            .Select(i => new AiToolExecution { ToolName = $"tool_{i}", Result = "ok" })
            .ToList();

        await store.PersistAsync(StorageKey);

        var reloaded = new AiChatThreadStore(_js);
        (await reloaded.LoadAsync(StorageKey)).Should().BeTrue();
        reloaded.EnsureThread("model");
        reloaded.ActiveEntries[0].Tools.Should().HaveCount(20);
        reloaded.ActiveEntries[0].Tools[^1].ToolName.Should().Be("tool_19");
    }

    [Fact]
    public async Task Persist_truncates_a_long_tool_result_instead_of_dropping_the_thread()
    {
        var store = new AiChatThreadStore(_js);
        var thread = store.EnsureThread("model");
        thread.Entries[0].Tools =
        [
            new AiToolExecution
            {
                ToolName = "get_snapshot",
                Result = new string('x', 500_000)
            }
        ];

        await store.PersistAsync(StorageKey);

        _js.Storage.Should().ContainKey(StorageKey, "a read tool must not push the thread past the size cap");
        var reloaded = new AiChatThreadStore(_js);
        (await reloaded.LoadAsync(StorageKey)).Should().BeTrue();
        reloaded.EnsureThread("model");
        var result = reloaded.ActiveEntries[0].Tools[0].Result;
        result.Should().HaveLength(4_001);
        result.Should().EndWith("…");
    }

    [Fact]
    public async Task Persist_skips_the_write_when_the_payload_is_too_large()
    {
        var store = new AiChatThreadStore(_js);
        var thread = store.EnsureThread("model");
        thread.Entries[0].Message.Content = new string('x', 500_000);

        await store.PersistAsync(StorageKey);

        _js.Storage.Should().BeEmpty();
        _js.Calls.Should().NotContain("localStorage.setItem");
    }

    [Fact]
    public async Task Persist_swallows_a_storage_failure()
    {
        _js.FailWrites = true;
        var store = new AiChatThreadStore(_js);
        store.EnsureThread("model");

        var act = () => store.PersistAsync(StorageKey);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public void NewThread_inserts_at_the_front_and_caps_the_list()
    {
        var store = new AiChatThreadStore(_js);
        store.EnsureThread("model");

        for (var i = 0; i < 25; i++)
        {
            store.NewThread("model");
        }

        store.Threads.Should().HaveCount(20);
        store.Threads[0].Id.Should().Be(store.ActiveThreadId);
        store.ActiveEntries[0].Message.Content.Should().Contain("New chat started");
    }

    [Fact]
    public void DeleteThread_keeps_the_last_thread()
    {
        var store = new AiChatThreadStore(_js);
        var thread = store.EnsureThread("model");

        store.DeleteThread(thread.Id).Should().BeFalse();
        store.Threads.Should().ContainSingle();

        var created = store.NewThread("model");
        store.DeleteThread(created.Id).Should().BeTrue();
        store.Threads.Should().ContainSingle();
        store.ActiveThreadId.Should().Be(thread.Id, "deleting the active thread selects the remaining one");
    }

    [Fact]
    public void ClearActive_keeps_one_greeting_entry()
    {
        var store = new AiChatThreadStore(_js);
        var thread = store.EnsureThread("model");
        thread.Entries.Add(new AiChatEntry { Message = AiChatMessage.User("hello") });

        store.ClearActive("model");

        thread.Entries.Should().ContainSingle();
        thread.Entries[0].Message.Role.Should().Be("assistant");
        thread.Entries[0].Message.Content.Should().Contain("Chat history cleared");
        thread.UpdatedAt.Should().BeAfter(DateTime.UtcNow.AddMinutes(-1));
    }

    [Fact]
    public void EnsureThread_creates_one_greeting_and_repairs_a_missing_active_id()
    {
        var store = new AiChatThreadStore(_js);

        var first = store.EnsureThread("model");
        var second = store.EnsureThread("model");

        second.Should().BeSameAs(first);
        store.Threads.Should().ContainSingle();
        store.BootGreetingId.Should().Be(first.Id);

        store.ActiveThreadId = "missing";
        store.EnsureThread("model").Id.Should().Be(first.Id);
    }

    private static string StoredJson(params (string Id, string Title, DateTime UpdatedAt, int MessageCount)[] threads) =>
        JsonSerializer.Serialize(threads.Select(t => new
        {
            t.Id,
            t.Title,
            t.UpdatedAt,
            Messages = Enumerable.Range(0, t.MessageCount)
                .Select(i => AiChatMessage.User($"question {i}"))
                .ToList()
        }));

    private sealed class FakeJsRuntime : IJSRuntime
    {
        public Dictionary<string, string?> Storage { get; } = [with(StringComparer.Ordinal)];

        public List<string> Calls { get; } = [];

        public bool FailReads { get; set; }

        public bool FailWrites { get; set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            Calls.Add(identifier);
            switch (identifier)
            {
                case "localStorage.getItem":
                    if (FailReads)
                    {
                        throw new InvalidOperationException("storage is unavailable");
                    }

                    var key = (string)args![0]!;
                    var value = Storage.GetValueOrDefault(key);
                    return ValueTask.FromResult((TValue)(object)value!);
                case "localStorage.setItem":
                    if (FailWrites)
                    {
                        throw new InvalidOperationException("storage is unavailable");
                    }

                    Storage[(string)args![0]!] = (string)args![1]!;
                    return ValueTask.FromResult(default(TValue)!);
                default:
                    throw new InvalidOperationException($"Unexpected JavaScript call '{identifier}'.");
            }
        }
    }
}
