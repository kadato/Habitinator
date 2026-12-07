using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace App.Web.Services;

public sealed partial class AiAssistantService
{
    private async Task<AiChatResponse> ChatResponsesProtocolAsync(
        Guid userId,
        ChatSetup setup,
        AiChatRequest request,
        CancellationToken cancellationToken)
    {
        var toolExecutions = new List<AiToolExecution>();
        var toolsSchema = GetFlatToolsSchema();

        var inputArray = BuildResponsesInput(request);

        var client = CreateProviderClient();
        var providerCall = new ProviderCallContext(
            client,
            setup.Endpoint,
            setup.ApiKey,
            setup.SharedKey,
            userId,
            toolExecutions);

        for (var iteration = 0; iteration < MaxToolIterations; iteration++)
        {
            var requestBody = new JsonObject
            {
                ["model"] = setup.Model,
                ["instructions"] = setup.SystemInstructions,
                ["input"] = inputArray.DeepClone(),
                ["tools"] = toolsSchema.DeepClone(),
                ["max_output_tokens"] = MaxOutputTokens
            };

            var (root, failure) = await PostProviderJsonAsync(providerCall, requestBody, cancellationToken);
            if (failure is not null)
            {
                return failure;
            }

            var outputArray = root?["output"]?.AsArray();
            if (outputArray is null || outputArray.Count == 0)
            {
                return new AiChatResponse
                {
                    Success = false,
                    Error = "No output returned by the AI provider.",
                    ToolExecutions = toolExecutions
                };
            }

            var functionCalls = new List<(string CallId, string Name, string Arguments)>();
            var messageTexts = new List<string>();
            CollectResponseItems(outputArray, functionCalls, messageTexts);

            if (functionCalls.Count == 0)
            {
                return new AiChatResponse
                {
                    Success = true,
                    Message = new AiChatMessage
                    {
                        Role = AiJsonKeys.Assistant,
                        Content = string.Join("\n\n", messageTexts),
                        Model = setup.Model
                    },
                    ToolExecutions = toolExecutions
                };
            }

            var assistantMsgDto = new AiChatMessage
            {
                Role = AiJsonKeys.Assistant,
                Content = string.Join("\n\n", messageTexts),
                ToolCalls = []
            };

            await AppendFunctionCallTurnsAsync(
                userId,
                functionCalls,
                assistantMsgDto,
                inputArray,
                toolExecutions,
                cancellationToken);
        }

        return new AiChatResponse
        {
            Success = true,
            Message = new AiChatMessage
            {
                Role = AiJsonKeys.Assistant,
                Content = "I completed the requested actions on your board.",
                Model = setup.Model
            },
            ToolExecutions = toolExecutions
        };
    }

    /// <summary>Reads the response output items into function calls and assistant message text.</summary>
    private static void CollectResponseItems(
        JsonArray outputArray,
        List<(string CallId, string Name, string Arguments)> functionCalls,
        List<string> messageTexts)
    {
        foreach (var item in outputArray)
        {
            var type = item?["type"]?.GetValue<string>();
            if (string.Equals(type, "function_call", StringComparison.OrdinalIgnoreCase))
            {
                functionCalls.Add(ReadFunctionCall(item));
            }
            else if (string.Equals(type, AiJsonKeys.Message, StringComparison.OrdinalIgnoreCase))
            {
                AddResponseMessageTexts(item, messageTexts);
            }
        }
    }

    /// <summary>
    ///     Reads message text from a response item. Malformed provider output throws here,
    ///     as it always has, instead of being silently skipped.
    /// </summary>
    private static void AddResponseMessageTexts(JsonNode? item, List<string> messageTexts)
    {
        var contentNode = item?[AiJsonKeys.Content];
        if (contentNode is JsonArray arr)
        {
            foreach (var c in arr)
            {
                AddResponseText(c?["text"]?.GetValue<string>(), messageTexts);
            }

            return;
        }

        if (contentNode is not null)
        {
            AddResponseText(contentNode.GetValue<string>(), messageTexts);
        }
    }

    private static void AddResponseText(string? text, List<string> messageTexts)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            messageTexts.Add(text);
        }
    }

    private static (string CallId, string Name, string Arguments) ReadFunctionCall(JsonNode? item) =>
        (
            item?[AiJsonKeys.CallId]?.GetValue<string>() ?? Guid.NewGuid().ToString("N"),
            item?["name"]?.GetValue<string>() ?? string.Empty,
            item?["arguments"]?.GetValue<string>() ?? "{}"
        );

    /// <summary>Executes every function call and appends both sides of the exchange to the next turn.</summary>
    private async Task AppendFunctionCallTurnsAsync(
        Guid userId,
        List<(string CallId, string Name, string Arguments)> functionCalls,
        AiChatMessage assistantMsgDto,
        JsonArray inputArray,
        List<AiToolExecution> toolExecutions,
        CancellationToken cancellationToken)
    {
        assistantMsgDto.ToolCalls ??= [];
        foreach (var (callId, fnName, fnArgs) in functionCalls)
        {
            assistantMsgDto.ToolCalls.Add(new AiToolCall
            {
                Id = callId,
                Type = "function",
                Function = new AiToolFunction
                {
                    Name = fnName,
                    Arguments = fnArgs
                }
            });

            inputArray.Add(new JsonObject
            {
                ["type"] = "function_call",
                [AiJsonKeys.CallId] = callId,
                ["name"] = fnName,
                ["arguments"] = fnArgs
            });

            var execution = await ExecuteToolAsync(userId, fnName, fnArgs, cancellationToken);
            toolExecutions.Add(execution);

            inputArray.Add(new JsonObject
            {
                ["type"] = "function_call_output",
                [AiJsonKeys.CallId] = callId,
                ["output"] = execution.Result
            });
        }
    }

    private static JsonArray BuildResponsesInput(AiChatRequest request)
    {
        var inputArray = new JsonArray();
        foreach (var msg in request.Messages)
        {
            if (string.Equals(msg.Role, "user", StringComparison.OrdinalIgnoreCase))
            {
                AddResponsesUserMessage(inputArray, msg);
            }
            else if (string.Equals(msg.Role, AiJsonKeys.Assistant, StringComparison.OrdinalIgnoreCase))
            {
                AddResponsesAssistantMessage(inputArray, msg);
            }
            else if (string.Equals(msg.Role, "tool", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(msg.ToolCallId))
            {
                inputArray.Add(new JsonObject
                {
                    ["type"] = "function_call_output",
                    [AiJsonKeys.CallId] = msg.ToolCallId,
                    ["output"] = msg.Content ?? string.Empty
                });
            }
        }

        return inputArray;
    }

    private static void AddResponsesUserMessage(JsonArray inputArray, AiChatMessage msg) =>
        inputArray.Add(new JsonObject
        {
            ["type"] = "message",
            ["role"] = "user",
            ["content"] = msg.Content ?? string.Empty
        });

    private static void AddResponsesAssistantMessage(JsonArray inputArray, AiChatMessage msg)
    {
        if (msg.ToolCalls is { Count: > 0 })
        {
            foreach (var tc in msg.ToolCalls)
            {
                inputArray.Add(new JsonObject
                {
                    ["type"] = "function_call",
                    [AiJsonKeys.CallId] = tc.Id,
                    ["name"] = tc.Function.Name,
                    ["arguments"] = tc.Function.Arguments
                });
            }
        }

        if (!string.IsNullOrWhiteSpace(msg.Content))
        {
            inputArray.Add(new JsonObject
            {
                ["type"] = "message",
                ["role"] = AiJsonKeys.Assistant,
                ["content"] = msg.Content
            });
        }
    }
}
