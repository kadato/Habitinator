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
        string model,
        string endpoint,
        string apiKey,
        bool sharedKey,
        string systemInstructions,
        AiChatRequest request,
        CancellationToken cancellationToken)
    {
        var toolExecutions = new List<AiToolExecution>();
        var toolsSchema = GetFlatToolsSchema();

        var inputArray = BuildResponsesInput(request);

        var client = CreateProviderClient();

        for (var iteration = 0; iteration < MaxToolIterations; iteration++)
        {
            var requestBody = new JsonObject
            {
                ["model"] = model,
                ["instructions"] = systemInstructions,
                ["input"] = inputArray.DeepClone(),
                ["tools"] = toolsSchema.DeepClone(),
                ["max_output_tokens"] = MaxOutputTokens
            };

            var (root, failure) = await PostProviderJsonAsync(client, endpoint, apiKey, sharedKey, userId, requestBody, toolExecutions, cancellationToken);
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

            foreach (var item in outputArray)
            {
                var type = item?["type"]?.GetValue<string>();
                if (string.Equals(type, "function_call", StringComparison.OrdinalIgnoreCase))
                {
                    var callId = item?["call_id"]?.GetValue<string>() ?? Guid.NewGuid().ToString("N");
                    var name = item?["name"]?.GetValue<string>() ?? string.Empty;
                    var args = item?["arguments"]?.GetValue<string>() ?? "{}";
                    functionCalls.Add((callId, name, args));
                }
                else if (string.Equals(type, "message", StringComparison.OrdinalIgnoreCase))
                {
                    var contentNode = item?["content"];
                    if (contentNode is JsonArray arr)
                    {
                        foreach (var c in arr)
                        {
                            var text = c?["text"]?.GetValue<string>();
                            if (!string.IsNullOrWhiteSpace(text))
                            {
                                messageTexts.Add(text);
                            }
                        }
                    }
                    else if (contentNode is not null)
                    {
                        var text = contentNode.GetValue<string>();
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            messageTexts.Add(text);
                        }
                    }
                }
            }

            if (functionCalls.Count == 0)
            {
                var assistantText = string.Join("\n\n", messageTexts);
                return new AiChatResponse
                {
                    Success = true,
                    Message = new AiChatMessage
                    {
                        Role = "assistant",
                        Content = assistantText,
                        Model = model
                    },
                    ToolExecutions = toolExecutions
                };
            }

            var assistantMsgDto = new AiChatMessage
            {
                Role = "assistant",
                Content = string.Join("\n\n", messageTexts),
                ToolCalls = []
            };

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
                    ["call_id"] = callId,
                    ["name"] = fnName,
                    ["arguments"] = fnArgs
                });

                var execution = await ExecuteToolAsync(userId, fnName, fnArgs, cancellationToken);
                toolExecutions.Add(execution);

                inputArray.Add(new JsonObject
                {
                    ["type"] = "function_call_output",
                    ["call_id"] = callId,
                    ["output"] = execution.Result
                });
            }
        }

        return new AiChatResponse
        {
            Success = true,
            Message = new AiChatMessage
            {
                Role = "assistant",
                Content = "I completed the requested actions on your board.",
                Model = model
            },
            ToolExecutions = toolExecutions
        };
    }

    private static JsonArray BuildResponsesInput(AiChatRequest request)
    {
        var inputArray = new JsonArray();
        foreach (var msg in request.Messages)
        {
            if (string.Equals(msg.Role, "user", StringComparison.OrdinalIgnoreCase))
            {
                inputArray.Add(new JsonObject
                {
                    ["type"] = "message",
                    ["role"] = "user",
                    ["content"] = msg.Content ?? string.Empty
                });
            }
            else if (string.Equals(msg.Role, "assistant", StringComparison.OrdinalIgnoreCase))
            {
                if (msg.ToolCalls is { Count: > 0 })
                {
                    foreach (var tc in msg.ToolCalls)
                    {
                        inputArray.Add(new JsonObject
                        {
                            ["type"] = "function_call",
                            ["call_id"] = tc.Id,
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
                        ["role"] = "assistant",
                        ["content"] = msg.Content
                    });
                }
            }
            else if (string.Equals(msg.Role, "tool", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(msg.ToolCallId))
            {
                inputArray.Add(new JsonObject
                {
                    ["type"] = "function_call_output",
                    ["call_id"] = msg.ToolCallId,
                    ["output"] = msg.Content ?? string.Empty
                });
            }
        }

        return inputArray;
    }
}
