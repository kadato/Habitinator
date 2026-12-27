#pragma warning disable S8949, S6966, S2325, CA1859 // Partial component: members read fields declared in the Razor part.
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Js;

using Microsoft.AspNetCore.Components.Web;

using MudBlazor;

namespace App.Shared.RCL.Components;

public partial class AiAssistantDrawer
{
    private async Task OnInputChangedAsync(string value)
    {
        _inputText = value;
        await UpdateMentionsAsync();
    }

    private async Task UpdateMentionsAsync()
    {
        _mentionItems.Clear();
        var atIndex = _inputText.LastIndexOf('@');
        if (atIndex < 0)
        {
            return;
        }
        var query = _inputText[(atIndex + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        if (query.Length < 1 && !_inputText.EndsWith('@'))
        {
            return;
        }
        try
        {
            _boardSnapshot ??= await BoardData.GetSnapshotAsync();
            var q = query.Trim();
            var matches = _boardSnapshot.Habits.Select(h => new AiChatMention(h.Title, Loc.Ai["Habit"]))
                .Concat(_boardSnapshot.Dailies.Select(d => new AiChatMention(d.Title, Loc.Ai["Daily"])))
                .Concat(_boardSnapshot.Todos.Select(t => new AiChatMention(t.Title, Loc.Ai["To-do"])))
                .Where(m => string.IsNullOrEmpty(q) || m.Title.Contains(q, StringComparison.OrdinalIgnoreCase))
                .Take(6)
                .ToList();
            _mentionItems.AddRange(matches);
        }
        catch
        {
            // Ignore load failures. Chat stays usable without local history.
        }
    }

    private Task PickMentionAsync(string title)
    {
        var atIndex = _inputText.LastIndexOf('@');
        if (atIndex >= 0)
        {
            var after = _inputText[(atIndex + 1)..];
            var spaceIndex = after.IndexOf(' ');
            var tail = spaceIndex >= 0 ? after[spaceIndex..] : string.Empty;
            _inputText = string.Concat(_inputText.AsSpan(0, atIndex).ToString(), "@", title, tail, spaceIndex < 0 ? " " : string.Empty);
        }
        _mentionItems.Clear();
        StateHasChanged();
        return Task.CompletedTask;
    }

    private static string ExpandSlashCommand(string text)
    {
        var trimmed = text.TrimStart();
        var spaceIndex = trimmed.IndexOf(' ');
        var command = spaceIndex < 0 ? trimmed : trimmed[..spaceIndex];
        var tail = spaceIndex < 0 ? string.Empty : trimmed[(spaceIndex + 1)..].Trim();
        return command.ToLowerInvariant() switch
        {
            "/plan" =>
                "Plan my day based on today dailies and active todos. " + tail,
            "/review" =>
                "Review what dailies and todos are left for today, including overdue. " + tail,
            "/suggest" =>
                "Suggest 3 positive daily habits for better focus and health. " + tail,
            "/retro" =>
                "Review yesterday's dailies. Use list_activity_events for yesterday, ask me which ones I completed, and log only what I confirm with log_past_activity. " + tail,
            "/week" =>
                "Use get_activity_overview and list_activity_events for the past 7 days. Summarize my focus time, consistency, and where I can improve. " + tail,
            "/timer" =>
                "Show my timer summary and focus minutes. " + tail,
            _ => text
        };
    }

    private async Task SendQuickPromptAsync(string prompt)
    {
        _inputText = prompt;
        await SendMessageAsync();
    }

    private async Task HandleKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Enter" && !e.ShiftKey && !_isSending && !_isStreaming)
        {
            await SendMessageAsync();
        }
    }

    private async Task HandleSendOrStopAsync()
    {
        if (_isStreaming || _isSending)
        {
            if (_streamCts is not null)
            {
                await _streamCts.CancelAsync();
            }
            _isStreaming = false;
            return;
        }

        await SendMessageAsync();
    }

    private async Task RetryLastAsync()
    {
        var entries = ThreadStore.ActiveThread?.Entries;
        if (entries is null)
        {
            return;
        }

        var lastUser = entries.LastOrDefault(e => e.Message.Role == "user");
        if (lastUser is null || _isSending)
        {
            return;
        }
        var failedIndex = entries.FindLastIndex(e => e.Message.Content?.StartsWith("⚠️", StringComparison.Ordinal) == true);
        if (failedIndex >= 0)
        {
            entries.RemoveAt(failedIndex);
        }
        await RestoreAndResendAsync(entries, lastUser);
    }

    private async Task RegenerateAsync()
    {
        var entries = ThreadStore.ActiveThread?.Entries;
        if (entries is null || entries.Count == 0 || _isSending)
        {
            return;
        }
        var lastAssistantIndex = entries.FindLastIndex(e => e.Message.Role == "assistant");
        if (lastAssistantIndex < 0)
        {
            return;
        }
        var lastUser = entries.Take(lastAssistantIndex).LastOrDefault(e => e.Message.Role == "user");
        if (lastUser is null)
        {
            return;
        }
        entries.RemoveAt(lastAssistantIndex);
        await RestoreAndResendAsync(entries, lastUser);
    }

    private async Task RestoreAndResendAsync(List<AiChatEntry> entries, AiChatEntry lastUser)
    {
        _inputText = lastUser.Message.Content ?? string.Empty;
        entries.Remove(lastUser);
        await ThreadStore.PersistAsync(_threadsStorageKey);
        await SendMessageAsync();
    }

    private async Task EditUserMessageAsync(int entryIndex)
    {
        var entries = ThreadStore.ActiveThread?.Entries;
        if (entries is null || entryIndex < 0 || entryIndex >= entries.Count || _isSending)
        {
            return;
        }
        var entry = entries[entryIndex];
        if (entry.Message.Role != "user")
        {
            return;
        }
        _inputText = entry.Message.Content ?? string.Empty;
        entries.RemoveRange(entryIndex, entries.Count - entryIndex);
        await ThreadStore.PersistAsync(_threadsStorageKey);
        StateHasChanged();
    }

    private static void ToggleToolDetails(AiChatEntry entry)
    {
        entry.ShowDetails = !entry.ShowDetails;
    }

    private async Task SendMessageAsync()
    {
        var raw = _inputText?.Trim();
        if (string.IsNullOrWhiteSpace(raw) || _isSending || !AiEnabled)
        {
            return;
        }

        var thread = ThreadStore.ActiveThread ?? ThreadStore.EnsureThread(_activeModel);

        if (raw.Equals("/help", StringComparison.OrdinalIgnoreCase))
        {
            await SendHelpAsync(thread, raw);
            return;
        }

        var assistantEntry = BeginReply(thread, raw);
        var requestToken = await ResetStreamTokenAsync();
        StateHasChanged();

        await ScrollToBottomAsync();
        await ThreadStore.PersistAsync(_threadsStorageKey);

        try
        {
            requestToken.ThrowIfCancellationRequested();
            await StreamReplyAsync(thread, assistantEntry, requestToken);
        }
        catch (OperationCanceledException)
        {
            if (string.IsNullOrWhiteSpace(assistantEntry.Message.Content))
            {
                assistantEntry.Message.Content = Loc.Ai["Stopped. The board was not changed."];
            }
        }
        catch (Exception ex)
        {
            assistantEntry.Message.Content = Loc.Ai["⚠️ Request failed: {0}", ex.Message];
            _announcement = Loc.Ai["Assistant request failed."];
            Snackbar.Add(ex.Message, Severity.Error);
        }
        finally
        {
            _isSending = false;
            _isStreaming = false;
            thread.UpdatedAt = DateTime.UtcNow;
            StateHasChanged();
            await ThreadStore.PersistAsync(_threadsStorageKey);
            await ScrollToBottomIfNearAsync();
        }
    }

    private async Task SendHelpAsync(AiChatThread thread, string raw)
    {
        _inputText = string.Empty;
        thread.Entries.Add(new AiChatEntry { Message = AiChatMessage.User(raw) });
        thread.Entries.Add(new AiChatEntry { Message = AiChatMessage.Assistant(Loc.Ai["Try /plan, /review, /suggest, /retro, /week, or /timer. Use @ to mention a board item by title."], _activeModel) });
        await ThreadStore.PersistAsync(_threadsStorageKey);
        StateHasChanged();
        await ScrollToBottomAsync();
    }

    /// <summary>Appends the user turn and the empty assistant turn, then arms the send state.</summary>
    private AiChatEntry BeginReply(AiChatThread thread, string raw)
    {
        var text = ExpandSlashCommand(raw);
        _inputText = string.Empty;
        _mentionItems.Clear();
        thread.Entries.Add(new AiChatEntry { Message = AiChatMessage.User(text) });
        thread.Title = text.Length <= 32 ? text : string.Concat(text.AsSpan(0, 31).ToString(), "…");
        thread.UpdatedAt = DateTime.UtcNow;
        var assistantEntry = new AiChatEntry { Message = AiChatMessage.Assistant(string.Empty, _activeModel) };
        thread.Entries.Add(assistantEntry);
        _isSending = true;
        _isStreaming = true;
        return assistantEntry;
    }

    private async Task<CancellationToken> ResetStreamTokenAsync()
    {
        var previous = _streamCts;
        var current = new CancellationTokenSource();
        _streamCts = current;
        if (previous is not null)
        {
            await previous.CancelAsync();
            previous.Dispose();
        }
        return current.Token;
    }

    private async Task StreamReplyAsync(AiChatThread thread, AiChatEntry assistantEntry, CancellationToken requestToken)
    {
        var request = new AiChatRequest
        {
            Messages = PruneContextMessages(thread.Entries.Take(thread.Entries.Count - 1).ToList()),
            ModelOverride = _activeModel,
            ClientTimeZoneId = TimeZoneInfo.Local.Id
        };

        var refreshedBoard = false;
        await foreach (var evt in AiService.StreamChatAsync(request, requestToken))
        {
            if (evt.Type == "tool_end" && evt.ToolExecution is not null)
            {
                assistantEntry.Tools.Add(evt.ToolExecution);
                _announcement = Loc.Ai["Board action finished: {0}.", evt.ToolExecution.ToolName];
                if (!refreshedBoard)
                {
                    refreshedBoard = true;
                    _ = NotifyBoardRefreshInBackgroundAsync();
                }
                StateHasChanged();
            }
            else if (evt.Type == "delta" && !string.IsNullOrEmpty(evt.Text))
            {
                assistantEntry.Message.Content = (assistantEntry.Message.Content ?? string.Empty) + evt.Text;
                RequestStreamRender();
            }
            else if (evt.Type == "done")
            {
                if (!string.IsNullOrWhiteSpace(evt.Model))
                {
                    assistantEntry.Message.Model = evt.Model;
                }

                _announcement = Loc.Ai["Assistant reply ready."];
            }
            else if (evt.Type == "error")
            {
                var errorMsg = evt.Error ?? Loc.Ai["Failed to receive response from AI provider."];
                assistantEntry.Message.Content = $"⚠️ {errorMsg}";
                _announcement = errorMsg;
                Snackbar.Add(errorMsg, Severity.Error);
            }
        }

        // The first tool result already started a background refresh.
        // Waiting for a second full sync here would keep the send button
        // disabled long after the answer finished streaming.
    }

    /// <summary>
    ///     Redeems the signed item list from a pending bulk archive card. The model never calls
    ///     this method. Only the Confirm archive button does.
    /// </summary>
    private async Task ConfirmBulkArchiveAsync(AiToolExecution tool)
    {
        if (_confirmingArchive || string.IsNullOrWhiteSpace(tool.ConfirmationToken))
        {
            return;
        }

        _confirmingArchive = true;
        try
        {
            var response = await AiService.ConfirmBulkArchiveAsync(
                new AiBulkArchiveConfirmRequest { Token = tool.ConfirmationToken },
                _disposeCts.Token);
            tool.ConfirmationToken = null;
            tool.ConfirmationPrompt = null;
            tool.IsSuccess = response.Success;
            tool.Result = response.Success
                ? Loc.Ai["Archived {0} items: {1}.", response.ArchivedCount, string.Join(", ", response.Titles.Select(title => $"'{title}'"))]
                : response.Error ?? Loc.Ai["Could not archive these items."];
            _announcement = response.Success
                ? Loc.Ai["Archived {0} items.", response.ArchivedCount]
                : tool.Result;
            if (response.Success)
            {
                _ = NotifyBoardRefreshInBackgroundAsync();
                Snackbar.Add(Loc.Ai["Archived {0} items.", response.ArchivedCount], Severity.Success);
            }
            else
            {
                Snackbar.Add(tool.Result, Severity.Error);
            }

            StateHasChanged();
            await ThreadStore.PersistAsync(_threadsStorageKey);
        }
        catch (Exception ex)
        {
            tool.IsSuccess = false;
            tool.Result = Loc.Ai["Could not archive these items: {0}", ex.Message];
            _announcement = tool.Result;
            Snackbar.Add(tool.Result, Severity.Error);
            StateHasChanged();
        }
        finally
        {
            _confirmingArchive = false;
        }
    }

    private static List<AiChatMessage> PruneContextMessages(List<AiChatEntry> entries)
    {
        var recent = entries.TakeLast(14).ToList();
        List<AiChatMessage> pruned = [];

        for (var i = 0; i < recent.Count; i++)
        {
            var msg = recent[i].Message;
            if (i < recent.Count - 4 && msg.Role == "assistant" && msg.ToolCalls is { Count: > 0 })
            {
                pruned.Add(new AiChatMessage
                {
                    Role = msg.Role,
                    Content = !string.IsNullOrWhiteSpace(msg.Content) ? msg.Content : "Executed board tools.",
                    Model = msg.Model
                });
            }
            else
            {
                pruned.Add(msg);
            }
        }

        return pruned;
    }

    private async Task NotifyBoardRefreshInBackgroundAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await RemoteRefresh.NotifyFromRemoteAsync(cts.Token);
        }
        catch
        {
            // The periodic sync covers errors.
        }
    }

    private async Task QuickAddFromAiAsync(AiChatSuggestedItem item)
    {
        try
        {
            var created = await BoardData.CreateItemAsync(item.Section, item.Title);
            if (created is not null)
            {
                // The create is local-first and already queued a sync. Refresh
                // other subscribers in the background so the toast does not wait
                // on the refresh.
                _ = NotifyBoardRefreshInBackgroundAsync();
                Snackbar.Add(Loc.Ai["Added {0} '{1}' to your board.", item.Section, item.Title], Severity.Success);
            }
        }
        catch (Exception ex)
        {
            Snackbar.Add(Loc.Ai["Could not add item: {0}", ex.Message], Severity.Error);
        }
    }

    private Task DeleteActiveThreadAsync() => DeleteThreadAsync(ThreadStore.ActiveThreadId);

    private async Task DeleteThreadAsync(string threadId)
    {
        if (ThreadStore.Threads.Count <= 1)
        {
            return;
        }
        var thread = ThreadStore.Threads.FirstOrDefault(t => t.Id == threadId);
        if (thread is null)
        {
            return;
        }

        if (threadId == ThreadStore.ActiveThreadId && _streamCts is not null)
        {
            try
            {
                await _streamCts.CancelAsync();
            }
            catch (ObjectDisposedException)
            {
                // The stream finished between the click and the cancel.
            }
        }

        if (!ThreadStore.DeleteThread(threadId))
        {
            return;
        }

        await ThreadStore.PersistAsync(_threadsStorageKey);
        StateHasChanged();
    }

    private Task CopyToClipboardAsync(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return Task.CompletedTask;
        }

        return ClipboardCopy.CopyAsync(JS, Snackbar, content, Loc.Ai["Copied to clipboard."]);
    }

    private void RequestStreamRender()
    {
        if (Interlocked.Exchange(ref _streamRenderScheduled, 1) != 0)
        {
            return;
        }

        _ = CoalesceStreamRenderAsync();
    }

    private async Task CoalesceStreamRenderAsync()
    {
        var pending = true;
        try
        {
            await Task.Delay(StreamRenderIntervalMs, _disposeCts.Token);
            if (_disposed)
            {
                return;
            }

            pending = false;
            Interlocked.Exchange(ref _streamRenderScheduled, 0);
            await InvokeAsync(StateHasChanged);
            await ScrollToBottomIfNearAsync();
        }
        catch (OperationCanceledException)
        {
            // The drawer closed before the render ran.
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            // The drawer or renderer shut down before the render ran.
        }
        finally
        {
            if (pending)
            {
                Interlocked.Exchange(ref _streamRenderScheduled, 0);
            }
        }
    }

    private Task ScrollToBottomAsync() => InvokeAiChatScrollAsync(scrollToBottom: true, delayMs: 50);

    /// <summary>The reader follows new tokens only when it is already near the bottom. Otherwise the reader shows a "Latest" jump button.</summary>
    private Task ScrollToBottomIfNearAsync() => InvokeAiChatScrollAsync(scrollToBottom: false, delayMs: 0);

    private async Task InvokeAiChatScrollAsync(bool scrollToBottom, int delayMs)
    {
        try
        {
            if (delayMs > 0)
            {
                await Task.Delay(delayMs, _disposeCts.Token);
            }

            await (scrollToBottom
                ? AiChatJs.SafeScrollToBottomAsync(JS, _disposeCts.Token)
                : AiChatJs.SafeScrollIfNearAsync(JS, _disposeCts.Token));
        }
        catch (OperationCanceledException)
        {
            // Drawer disposed before delayed scroll ran.
        }
    }

    private async Task ClearChatAsync()
    {
        ThreadStore.ClearActive(_activeModel);
        await ThreadStore.PersistAsync(_threadsStorageKey);
        StateHasChanged();
        await ScrollToBottomAsync();
    }

}
