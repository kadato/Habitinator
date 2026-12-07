using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

namespace App.Web.Services;

public sealed partial class AiAssistantService
{
    /// <summary>
    ///     Proxies the provider's server-sent events instead of waiting for the full response.
    ///     Tool calls are accumulated across deltas, executed, and fed back into the next turn.
    /// </summary>
    public async IAsyncEnumerable<AiChatStreamEvent> StreamChatAsync(
        Guid userId,
        AiPreferences preferences,
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var preparation = await PrepareChatAsync(userId, preferences, request, cancellationToken);
        if (preparation.Setup is not { } setup)
        {
            yield return new AiChatStreamEvent
            {
                Type = AiJsonKeys.Error,
                Error = preparation.Error ?? "Failed to prepare the AI request."
            };
            yield break;
        }

        var events = IsResponsesProtocol(setup.Model, setup.Endpoint)
            ? StreamResponsesAsync(userId, setup, request, cancellationToken)
            : StreamCompletionsAsync(userId, setup, request, cancellationToken);

        await foreach (var evt in events.WithCancellation(cancellationToken))
        {
            yield return evt;
        }
    }

    private async IAsyncEnumerable<AiChatStreamEvent> StreamCompletionsAsync(
        Guid userId,
        ChatSetup setup,
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var messages = BuildCompletionsMessages(request, setup.SystemInstructions);
        var tools = GetToolsSchema();
        var client = CreateProviderClient();

        for (var iteration = 0; iteration < MaxToolIterations; iteration++)
        {
            var requestBody = BuildCompletionsStreamRequest(setup, messages, tools);

            var (response, sendError) = await SendStreamingRequestAsync(
                client,
                setup.Endpoint,
                setup.ApiKey,
                requestBody,
                cancellationToken);
            if (response is null)
            {
                yield return StreamError(sendError);
                yield break;
            }

            var state = new CompletionsStreamState();
            await foreach (var evt in ReadCompletionsStreamAsync(response, setup, state, cancellationToken))
            {
                yield return evt;
            }

            if (state.Error is not null)
            {
                yield return StreamError(state.Error);
                yield break;
            }

            await RecordStreamingUsageAsync(userId, setup.SharedKey, state.UsageRoot, cancellationToken);

            if (state.ToolCalls.Count == 0)
            {
                yield return FinishTurn(state.Content, setup);
                yield break;
            }

            await foreach (var evt in ApplyCompletionsToolCallsAsync(userId, state.ToolCalls, state.Content, messages, cancellationToken))
            {
                yield return evt;
            }
        }

        yield return new AiChatStreamEvent
        {
            Type = AiJsonKeys.Delta,
            Text = "I completed the requested actions on your board.",
            Model = setup.Model
        };
        yield return new AiChatStreamEvent { Type = "done", Model = setup.Model };
    }

    /// <summary>Builds one completions turn, asking for usage only when the operator pays for the key.</summary>
    private static JsonObject BuildCompletionsStreamRequest(ChatSetup setup, JsonArray messages, JsonNode tools)
    {
        var requestBody = new JsonObject
        {
            ["model"] = setup.Model,
            ["messages"] = messages.DeepClone(),
            ["tools"] = tools.DeepClone(),
            ["temperature"] = 0.3,
            ["max_tokens"] = MaxOutputTokens,
            ["stream"] = true
        };
        if (setup.SharedKey)
        {
            requestBody["stream_options"] = new JsonObject { ["include_usage"] = true };
        }

        return requestBody;
    }

    /// <summary>Consumes one completions SSE response into text deltas and accumulated tool calls.</summary>
    private static async IAsyncEnumerable<AiChatStreamEvent> ReadCompletionsStreamAsync(
        HttpResponseMessage response,
        ChatSetup setup,
        CompletionsStreamState state,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
                var message = ExtractErrorMessage(errorBody) ?? $"HTTP {(int)response.StatusCode} ({response.ReasonPhrase})";
                state.Error = $"AI provider returned error: {message}";
                yield break;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            await foreach (var frame in ReadSseAsync(stream, cancellationToken))
            {
                if (frame.Error is not null)
                {
                    state.Error = frame.Error;
                    yield break;
                }

                var root = frame.Root;
                if (root?["usage"] is not null)
                {
                    state.UsageRoot = root;
                }

                var delta = root?["choices"]?[0]?[AiJsonKeys.Delta];
                if (delta is null)
                {
                    continue;
                }

                var text = ReadString(delta[AiJsonKeys.Content]);
                if (!string.IsNullOrEmpty(text))
                {
                    state.Content.Append(text);
                    yield return new AiChatStreamEvent
                    {
                        Type = AiJsonKeys.Delta,
                        Text = text,
                        Model = setup.Model
                    };
                }

                AccumulateCompletionsToolCalls(delta, state.ToolCalls);
            }
        }
    }

    /// <summary>Appends the assistant turn and each tool result, yielding one event per finished tool.</summary>
    private async IAsyncEnumerable<AiChatStreamEvent> ApplyCompletionsToolCallsAsync(
        Guid userId,
        Dictionary<int, PendingToolCall> toolCalls,
        StringBuilder content,
        JsonArray messages,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var assistantToolCalls = new JsonArray();
        messages.Add(new JsonObject
        {
            ["role"] = "assistant",
            [AiJsonKeys.Content] = content.Length > 0 ? content.ToString() : null,
            ["tool_calls"] = assistantToolCalls
        });

        foreach (var call in toolCalls.OrderBy(x => x.Key).Select(x => x.Value))
        {
            if (string.IsNullOrWhiteSpace(call.Id))
            {
                call.Id = Guid.NewGuid().ToString("N");
            }

            assistantToolCalls.Add(new JsonObject
            {
                ["id"] = call.Id,
                ["type"] = AiJsonKeys.Function,
                [AiJsonKeys.Function] = new JsonObject
                {
                    ["name"] = call.Name,
                    [AiJsonKeys.Arguments] = call.Arguments.ToString()
                }
            });

            var execution = await ExecuteToolAsync(userId, call.Name, call.Arguments.ToString(), cancellationToken);
            messages.Add(new JsonObject
            {
                ["role"] = "tool",
                ["tool_call_id"] = call.Id,
                ["name"] = call.Name,
                [AiJsonKeys.Content] = execution.Result
            });

            yield return new AiChatStreamEvent
            {
                Type = "tool_end",
                ToolExecution = execution
            };
        }
    }

    private async IAsyncEnumerable<AiChatStreamEvent> StreamResponsesAsync(
        Guid userId,
        ChatSetup setup,
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var input = BuildResponsesInput(request);
        var tools = GetFlatToolsSchema();
        var client = CreateProviderClient();

        for (var iteration = 0; iteration < MaxToolIterations; iteration++)
        {
            var requestBody = new JsonObject
            {
                ["model"] = setup.Model,
                ["instructions"] = setup.SystemInstructions,
                ["input"] = input.DeepClone(),
                ["tools"] = tools.DeepClone(),
                ["max_output_tokens"] = MaxOutputTokens,
                ["stream"] = true
            };

            var (response, sendError) = await SendStreamingRequestAsync(
                client,
                setup.Endpoint,
                setup.ApiKey,
                requestBody,
                cancellationToken);
            if (response is null)
            {
                yield return StreamError(sendError);
                yield break;
            }

            var state = new ResponsesStreamState();
            await foreach (var evt in ReadResponsesStreamAsync(response, setup, state, cancellationToken))
            {
                yield return evt;
            }

            if (state.Error is not null)
            {
                yield return StreamError(state.Error);
                yield break;
            }

            if (ExtractCompletedResponseText(state, setup) is { } completedEvent)
            {
                yield return completedEvent;
            }

            ApplyCompletedResponseCalls(state.CompletedResponse, state.ToolCalls);
            await RecordStreamingUsageAsync(userId, setup.SharedKey, state.CompletedResponse, cancellationToken);

            if (state.ToolCalls.Count == 0)
            {
                yield return FinishTurn(state.Content, setup);
                yield break;
            }

            await foreach (var evt in ApplyResponsesToolCallsAsync(userId, state.ToolCalls, input, cancellationToken))
            {
                yield return evt;
            }
        }

        yield return new AiChatStreamEvent
        {
            Type = AiJsonKeys.Delta,
            Text = "I completed the requested actions on your board.",
            Model = setup.Model
        };
        yield return new AiChatStreamEvent { Type = "done", Model = setup.Model };
    }

    /// <summary>Consumes one responses SSE response, including function-call argument deltas.</summary>
    private static async IAsyncEnumerable<AiChatStreamEvent> ReadResponsesStreamAsync(
        HttpResponseMessage response,
        ChatSetup setup,
        ResponsesStreamState state,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
                var message = ExtractErrorMessage(errorBody) ?? $"HTTP {(int)response.StatusCode} ({response.ReasonPhrase})";
                state.Error = $"AI provider returned error: {message}";
                yield break;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            await foreach (var frame in ReadSseAsync(stream, cancellationToken))
            {
                if (frame.Error is not null)
                {
                    state.Error = frame.Error;
                    yield break;
                }

                if (HandleResponsesEvent(frame.Root, setup, state) is { } deltaEvent)
                {
                    yield return deltaEvent;
                }
            }
        }
    }

    /// <summary>Applies one responses stream event and returns a text delta when the event carries one.</summary>
    private static AiChatStreamEvent? HandleResponsesEvent(JsonNode? root, ChatSetup setup, ResponsesStreamState state)
    {
        var type = ReadString(root?["type"]);
        switch (type)
        {
            case "response.output_text.delta":
                return AppendOutputText(root, setup, state);
            case "response.output_item.added":
            case "response.output_item.done":
                ApplyResponseItem(root?["item"], root?["output_index"], state.ToolCalls);
                return null;
            case "response.function_call_arguments.delta":
                {
                    var index = ReadInt(root?["output_index"]);
                    var call = GetResponseCall(state.ToolCalls, index);
                    call.Arguments.Append(ReadString(root?[AiJsonKeys.Delta]) ?? string.Empty);
                    return null;
                }
            case "response.completed":
                state.CompletedResponse = root?["response"];
                return null;
            case "response.failed":
                state.Error = ReadResponseFailure(root);
                return null;
            case AiJsonKeys.Error:
                state.Error = ReadResponseError(root);
                return null;
            default:
                return null;
        }
    }

    private static string ReadResponseFailure(JsonNode? root) =>
        ReadString(root?["response"]?[AiJsonKeys.Error]?[AiJsonKeys.Message])
        ?? "The AI provider failed the request.";

    private static string ReadResponseError(JsonNode? root) =>
        ReadString(root?[AiJsonKeys.Message])
        ?? ReadString(root?[AiJsonKeys.Error]?[AiJsonKeys.Message])
        ?? "The AI provider returned an error.";

    private static AiChatStreamEvent? AppendOutputText(JsonNode? root, ChatSetup setup, ResponsesStreamState state)
    {
        var text = ReadString(root?[AiJsonKeys.Delta]);
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        state.Content.Append(text);
        return new AiChatStreamEvent
        {
            Type = AiJsonKeys.Delta,
            Text = text,
            Model = setup.Model
        };
    }

    /// <summary>Emits text that only arrived in the completed response, never as a delta.</summary>
    private static AiChatStreamEvent? ExtractCompletedResponseText(ResponsesStreamState state, ChatSetup setup)
    {
        var completedText = ReadCompletedResponseText(state.CompletedResponse);
        if (completedText is null || state.Content.Length > 0)
        {
            return null;
        }

        state.Content.Append(completedText);
        return new AiChatStreamEvent
        {
            Type = AiJsonKeys.Delta,
            Text = completedText,
            Model = setup.Model
        };
    }

    /// <summary>Appends the response function calls and each tool result to the next turn's input.</summary>
    private async IAsyncEnumerable<AiChatStreamEvent> ApplyResponsesToolCallsAsync(
        Guid userId,
        Dictionary<int, PendingResponseToolCall> toolCalls,
        JsonArray input,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var call in toolCalls.OrderBy(x => x.Key).Select(x => x.Value))
        {
            input.Add(new JsonObject
            {
                ["type"] = "function_call",
                ["call_id"] = call.CallId,
                ["name"] = call.Name,
                [AiJsonKeys.Arguments] = call.ArgumentsText
            });

            var execution = await ExecuteToolAsync(userId, call.Name, call.ArgumentsText, cancellationToken);
            input.Add(new JsonObject
            {
                ["type"] = "function_call_output",
                ["call_id"] = call.CallId,
                ["output"] = execution.Result
            });

            yield return new AiChatStreamEvent
            {
                Type = "tool_end",
                ToolExecution = execution
            };
        }
    }

    private async Task<(HttpResponseMessage? Response, string? Error)> SendStreamingRequestAsync(
        HttpClient client,
        string endpoint,
        string apiKey,
        JsonObject requestBody,
        CancellationToken cancellationToken)
    {
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint);
        httpRequest.Content = new StringContent(
            requestBody.ToJsonString(),
            Encoding.UTF8,
            "application/json");
        AddProviderHeaders(httpRequest, apiKey);
        httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        try
        {
            var response = await client.SendAsync(
                httpRequest,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            return (response, null);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to stream from the AI provider at {Endpoint}", endpoint);
            return (null, $"AI request failed: {ex.Message}");
        }
    }

    private async Task RecordStreamingUsageAsync(
        Guid userId,
        bool sharedKey,
        JsonNode? usageRoot,
        CancellationToken cancellationToken)
    {
        if (!sharedKey || usageRoot is null)
        {
            return;
        }

        try
        {
            var (inputTokens, outputTokens) = AiQuotaService.ReadUsage(usageRoot);
            if (inputTokens > 0 || outputTokens > 0)
            {
                await quota.RecordUsageAsync(userId, inputTokens, outputTokens, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not record token usage from a streamed AI response.");
        }
    }

    private static async IAsyncEnumerable<SseFrame> ReadSseAsync(
        Stream stream,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (!cancellationToken.IsCancellationRequested)
        {
            var (frame, stop) = await ReadSseFrameAsync(reader, cancellationToken);
            if (frame is not null)
            {
                yield return frame;
            }

            if (stop)
            {
                yield break;
            }
        }
    }

    /// <summary>Reads one SSE line. <c>stop</c> ends the stream, either cleanly or with an error frame.</summary>
    private static async Task<(SseFrame? Frame, bool Stop)> ReadSseFrameAsync(
        StreamReader reader,
        CancellationToken cancellationToken)
    {
        string? line;
        try
        {
            line = await reader.ReadLineAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // The client stopped the stream.
            return (null, true);
        }
        catch (Exception ex)
        {
            return (new SseFrame(null, $"AI stream failed: {ex.Message}"), true);
        }

        if (line is null)
        {
            return (null, true);
        }

        if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return (null, false);
        }

        var payload = line[5..].Trim();
        if (payload.Length == 0)
        {
            return (null, false);
        }

        if (payload == "[DONE]")
        {
            return (null, true);
        }

        try
        {
            return (new SseFrame(JsonNode.Parse(payload), null), false);
        }
        catch
        {
            // Providers occasionally send keepalive or partial frames.
            return (null, false);
        }
    }

    private static void AccumulateCompletionsToolCalls(JsonNode delta, Dictionary<int, PendingToolCall> toolCalls)
    {
        var deltas = delta["tool_calls"]?.AsArray();
        if (deltas is null)
        {
            return;
        }

        foreach (var item in deltas)
        {
            var index = ReadInt(item?["index"]);
            if (!toolCalls.TryGetValue(index, out var call))
            {
                call = new PendingToolCall();
                toolCalls[index] = call;
            }

            var id = ReadString(item?["id"]);
            if (!string.IsNullOrWhiteSpace(id))
            {
                call.Id = id;
            }

            var name = ReadString(item?[AiJsonKeys.Function]?["name"]);
            if (!string.IsNullOrWhiteSpace(name))
            {
                call.Name = name;
            }

            var arguments = ReadString(item?[AiJsonKeys.Function]?[AiJsonKeys.Arguments]);
            if (!string.IsNullOrEmpty(arguments))
            {
                call.Arguments.Append(arguments);
            }
        }
    }

    private static void ApplyResponseItem(JsonNode? item, JsonNode? outputIndexNode, Dictionary<int, PendingResponseToolCall> toolCalls)
    {
        if (!string.Equals(ReadString(item?["type"]), "function_call", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var call = GetResponseCall(toolCalls, ReadInt(outputIndexNode));
        var callId = ReadString(item?["call_id"]);
        if (!string.IsNullOrWhiteSpace(callId))
        {
            call.CallId = callId;
        }

        var name = ReadString(item?["name"]);
        if (!string.IsNullOrWhiteSpace(name))
        {
            call.Name = name;
        }

        var arguments = ReadString(item?[AiJsonKeys.Arguments]);
        if (!string.IsNullOrEmpty(arguments))
        {
            call.FinalArguments = arguments;
        }
    }

    private static void ApplyCompletedResponseCalls(JsonNode? completedResponse, Dictionary<int, PendingResponseToolCall> toolCalls)
    {
        var output = completedResponse?["output"]?.AsArray();
        if (output is null)
        {
            return;
        }

        for (var i = 0; i < output.Count; i++)
        {
            ApplyResponseItem(output[i], i, toolCalls);
        }
    }

    private static string? ReadCompletedResponseText(JsonNode? completedResponse)
    {
        var output = completedResponse?["output"]?.AsArray();
        if (output is null)
        {
            return null;
        }

        var texts = new List<string>();
        foreach (var item in output)
        {
            AddCompletedMessageTexts(item, texts);
        }

        return texts.Count > 0 ? string.Join("\n\n", texts) : null;
    }

    private static void AddCompletedMessageTexts(JsonNode? item, List<string> texts)
    {
        if (!string.Equals(ReadString(item?["type"]), AiJsonKeys.Message, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var contentNode = item?[AiJsonKeys.Content];
        if (contentNode is JsonArray parts)
        {
            foreach (var part in parts)
            {
                AddCompletedText(ReadString(part?["text"]), texts);
            }

            return;
        }

        AddCompletedText(ReadString(contentNode), texts);
    }

    private static void AddCompletedText(string? text, List<string> texts)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            texts.Add(text);
        }
    }

    private static PendingResponseToolCall GetResponseCall(
        Dictionary<int, PendingResponseToolCall> toolCalls,
        int index)
    {
        if (!toolCalls.TryGetValue(index, out var call))
        {
            call = new PendingResponseToolCall();
            toolCalls[index] = call;
        }

        return call;
    }

    private static int ReadInt(JsonNode? node)
    {
        try
        {
            return node?.GetValue<int>() ?? 0;
        }
        catch
        {
            return 0;
        }
    }

    private static string? ReadString(JsonNode? node)
    {
        try
        {
            return node?.GetValue<string>();
        }
        catch
        {
            return null;
        }
    }

    private static AiChatStreamEvent StreamError(string? message) => new()
    {
        Type = AiJsonKeys.Error,
        Error = message ?? "Failed to receive response from the AI provider."
    };

    /// <summary>Ends a turn with a done event when text arrived, or an error when the provider sent nothing.</summary>
    private static AiChatStreamEvent FinishTurn(StringBuilder content, ChatSetup setup) =>
        content.Length == 0
            ? StreamError("The AI provider returned an empty response.")
            : new AiChatStreamEvent { Type = "done", Model = setup.Model };

    private sealed class CompletionsStreamState
    {
        public StringBuilder Content { get; } = new();

        public Dictionary<int, PendingToolCall> ToolCalls { get; } = [];

        public JsonNode? UsageRoot { get; set; }

        public string? Error { get; set; }
    }

    private sealed class ResponsesStreamState
    {
        public StringBuilder Content { get; } = new();

        public Dictionary<int, PendingResponseToolCall> ToolCalls { get; } = [];

        public JsonNode? CompletedResponse { get; set; }

        public string? Error { get; set; }
    }

    private sealed class PendingToolCall
    {
        public string Id { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public StringBuilder Arguments { get; } = new();
    }

    private sealed class PendingResponseToolCall
    {
        public string CallId { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public StringBuilder Arguments { get; } = new();

        public string FinalArguments { get; set; } = string.Empty;

        public string ArgumentsText => !string.IsNullOrEmpty(FinalArguments)
            ? FinalArguments
            : Arguments.ToString();
    }

    private sealed record SseFrame(JsonNode? Root, string? Error);
}
