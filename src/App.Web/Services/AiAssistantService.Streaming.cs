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
                Type = "error",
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

            var content = new StringBuilder();
            var toolCalls = new Dictionary<int, PendingToolCall>();
            JsonNode? usageRoot = null;
            string? streamError = null;

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
                    var message = ExtractErrorMessage(errorBody) ?? $"HTTP {(int)response.StatusCode} ({response.ReasonPhrase})";
                    yield return StreamError($"AI provider returned error: {message}");
                    yield break;
                }

                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                await foreach (var frame in ReadSseAsync(stream, cancellationToken))
                {
                    if (frame.Error is not null)
                    {
                        streamError = frame.Error;
                        break;
                    }

                    var root = frame.Root;
                    if (root?["usage"] is not null)
                    {
                        usageRoot = root;
                    }

                    var delta = root?["choices"]?[0]?["delta"];
                    if (delta is null)
                    {
                        continue;
                    }

                    var text = ReadString(delta["content"]);
                    if (!string.IsNullOrEmpty(text))
                    {
                        content.Append(text);
                        yield return new AiChatStreamEvent
                        {
                            Type = "delta",
                            Text = text,
                            Model = setup.Model
                        };
                    }

                    AccumulateCompletionsToolCalls(delta, toolCalls);
                }
            }

            if (streamError is not null)
            {
                yield return StreamError(streamError);
                yield break;
            }

            await RecordStreamingUsageAsync(userId, setup.SharedKey, usageRoot, cancellationToken);

            if (toolCalls.Count == 0)
            {
                if (content.Length == 0)
                {
                    yield return StreamError("The AI provider returned an empty response.");
                    yield break;
                }

                yield return new AiChatStreamEvent { Type = "done", Model = setup.Model };
                yield break;
            }

            var assistantToolCalls = new JsonArray();
            var assistantMessage = new JsonObject
            {
                ["role"] = "assistant",
                ["content"] = content.Length > 0 ? content.ToString() : null,
                ["tool_calls"] = assistantToolCalls
            };
            messages.Add(assistantMessage);

            foreach (var call in toolCalls.OrderBy(x => x.Key).Select(x => x.Value))
            {
                if (string.IsNullOrWhiteSpace(call.Id))
                {
                    call.Id = Guid.NewGuid().ToString("N");
                }

                assistantToolCalls.Add(new JsonObject
                {
                    ["id"] = call.Id,
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = call.Name,
                        ["arguments"] = call.Arguments.ToString()
                    }
                });

                var execution = await ExecuteToolAsync(userId, call.Name, call.Arguments.ToString(), cancellationToken);
                messages.Add(new JsonObject
                {
                    ["role"] = "tool",
                    ["tool_call_id"] = call.Id,
                    ["name"] = call.Name,
                    ["content"] = execution.Result
                });

                yield return new AiChatStreamEvent
                {
                    Type = "tool_end",
                    ToolExecution = execution
                };
            }
        }

        yield return new AiChatStreamEvent
        {
            Type = "delta",
            Text = "I completed the requested actions on your board.",
            Model = setup.Model
        };
        yield return new AiChatStreamEvent { Type = "done", Model = setup.Model };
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

            var content = new StringBuilder();
            var toolCalls = new Dictionary<int, PendingResponseToolCall>();
            JsonNode? completedResponse = null;
            string? streamError = null;

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
                    var message = ExtractErrorMessage(errorBody) ?? $"HTTP {(int)response.StatusCode} ({response.ReasonPhrase})";
                    yield return StreamError($"AI provider returned error: {message}");
                    yield break;
                }

                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                await foreach (var frame in ReadSseAsync(stream, cancellationToken))
                {
                    if (frame.Error is not null)
                    {
                        streamError = frame.Error;
                        break;
                    }

                    var root = frame.Root;
                    var type = ReadString(root?["type"]);
                    switch (type)
                    {
                        case "response.output_text.delta":
                            {
                                var text = ReadString(root?["delta"]);
                                if (!string.IsNullOrEmpty(text))
                                {
                                    content.Append(text);
                                    yield return new AiChatStreamEvent
                                    {
                                        Type = "delta",
                                        Text = text,
                                        Model = setup.Model
                                    };
                                }
                                break;
                            }
                        case "response.output_item.added":
                            ApplyResponseItem(root?["item"], root?["output_index"], toolCalls);
                            break;
                        case "response.function_call_arguments.delta":
                            {
                                var index = ReadInt(root?["output_index"]);
                                var call = GetResponseCall(toolCalls, index);
                                call.Arguments.Append(ReadString(root?["delta"]) ?? string.Empty);
                                break;
                            }
                        case "response.output_item.done":
                            ApplyResponseItem(root?["item"], root?["output_index"], toolCalls);
                            break;
                        case "response.completed":
                            completedResponse = root?["response"];
                            break;
                        case "response.failed":
                            streamError = ReadString(root?["response"]?["error"]?["message"])
                                ?? "The AI provider failed the request.";
                            break;
                        case "error":
                            streamError = ReadString(root?["message"])
                                ?? ReadString(root?["error"]?["message"])
                                ?? "The AI provider returned an error.";
                            break;
                        default:
                            break;
                    }
                }
            }

            if (streamError is not null)
            {
                yield return StreamError(streamError);
                yield break;
            }

            var completedText = ReadCompletedResponseText(completedResponse);
            if (completedText is not null && content.Length == 0)
            {
                content.Append(completedText);
                yield return new AiChatStreamEvent
                {
                    Type = "delta",
                    Text = completedText,
                    Model = setup.Model
                };
            }

            ApplyCompletedResponseCalls(completedResponse, toolCalls);
            await RecordStreamingUsageAsync(userId, setup.SharedKey, completedResponse, cancellationToken);

            if (toolCalls.Count == 0)
            {
                if (content.Length == 0)
                {
                    yield return StreamError("The AI provider returned an empty response.");
                    yield break;
                }

                yield return new AiChatStreamEvent { Type = "done", Model = setup.Model };
                yield break;
            }

            foreach (var call in toolCalls.OrderBy(x => x.Key).Select(x => x.Value))
            {
                input.Add(new JsonObject
                {
                    ["type"] = "function_call",
                    ["call_id"] = call.CallId,
                    ["name"] = call.Name,
                    ["arguments"] = call.ArgumentsText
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

        yield return new AiChatStreamEvent
        {
            Type = "delta",
            Text = "I completed the requested actions on your board.",
            Model = setup.Model
        };
        yield return new AiChatStreamEvent { Type = "done", Model = setup.Model };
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
            string? line = null;
            string? readError = null;
            try
            {
                line = await reader.ReadLineAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                // The client stopped the stream.
            }
            catch (Exception ex)
            {
                readError = $"AI stream failed: {ex.Message}";
            }

            if (readError is not null)
            {
                yield return new SseFrame(null, readError);
                yield break;
            }

            if (line is null)
            {
                yield break;
            }
            if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var payload = line[5..].Trim();
            if (payload.Length == 0)
            {
                continue;
            }

            if (payload == "[DONE]")
            {
                yield break;
            }

            JsonNode? root;
            try
            {
                root = JsonNode.Parse(payload);
            }
            catch
            {
                // Providers occasionally send keepalive or partial frames.
                continue;
            }

            yield return new SseFrame(root, null);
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

            var name = ReadString(item?["function"]?["name"]);
            if (!string.IsNullOrWhiteSpace(name))
            {
                call.Name = name;
            }

            var arguments = ReadString(item?["function"]?["arguments"]);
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

        var arguments = ReadString(item?["arguments"]);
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
            if (!string.Equals(ReadString(item?["type"]), "message", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var contentNode = item?["content"];
            if (contentNode is JsonArray parts)
            {
                foreach (var part in parts)
                {
                    var text = ReadString(part?["text"]);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        texts.Add(text);
                    }
                }
            }
            else
            {
                var text = ReadString(contentNode);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    texts.Add(text);
                }
            }
        }

        return texts.Count > 0 ? string.Join("\n\n", texts) : null;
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
        Type = "error",
        Error = message ?? "Failed to receive response from the AI provider."
    };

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
