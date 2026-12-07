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
    private async Task<AiChatResponse> ChatCompletionsProtocolAsync(
        Guid userId,
        ChatSetup setup,
        AiChatRequest request,
        CancellationToken cancellationToken)
    {
        var toolExecutions = new List<AiToolExecution>();
        var toolsSchema = GetToolsSchema();

        var messagesArray = BuildCompletionsMessages(request, setup.SystemInstructions);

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
                ["messages"] = messagesArray.DeepClone(),
                ["tools"] = toolsSchema.DeepClone(),
                ["temperature"] = 0.3,
                ["max_tokens"] = MaxOutputTokens
            };

            var (root, failure) = await PostProviderJsonAsync(providerCall, requestBody, cancellationToken);
            if (failure is not null)
            {
                return failure;
            }

            var choice = root?["choices"]?[0];
            var choiceMessage = choice?["message"];
            if (choiceMessage is null)
            {
                return new AiChatResponse
                {
                    Success = false,
                    Error = "No choices returned by the AI provider.",
                    ToolExecutions = toolExecutions
                };
            }

            var assistantRole = choiceMessage["role"]?.GetValue<string>() ?? "assistant";
            var assistantContent = choiceMessage[AiJsonKeys.Content]?.GetValue<string>() ?? string.Empty;
            var toolCallsNode = choiceMessage["tool_calls"]?.AsArray();

            if (toolCallsNode is null || toolCallsNode.Count == 0)
            {
                return new AiChatResponse
                {
                    Success = true,
                    Message = new AiChatMessage
                    {
                        Role = assistantRole,
                        Content = assistantContent,
                        Model = setup.Model
                    },
                    ToolExecutions = toolExecutions
                };
            }

            var assistantMsgDto = new AiChatMessage
            {
                Role = assistantRole,
                Content = assistantContent,
                ToolCalls = []
            };

            var assistantJsonObj = new JsonObject
            {
                ["role"] = assistantRole,
                [AiJsonKeys.Content] = string.IsNullOrWhiteSpace(assistantContent) ? null : assistantContent,
                ["tool_calls"] = toolCallsNode.DeepClone()
            };
            messagesArray.Add(assistantJsonObj);

            foreach (var tcNode in toolCallsNode)
            {
                var callId = tcNode?["id"]?.GetValue<string>() ?? Guid.NewGuid().ToString("N");
                var fnName = tcNode?[AiJsonKeys.Function]?["name"]?.GetValue<string>() ?? string.Empty;
                var fnArgs = tcNode?[AiJsonKeys.Function]?["arguments"]?.GetValue<string>() ?? "{}";

                assistantMsgDto.ToolCalls.Add(new AiToolCall
                {
                    Id = callId,
                    Type = AiJsonKeys.Function,
                    Function = new AiToolFunction
                    {
                        Name = fnName,
                        Arguments = fnArgs
                    }
                });

                var execution = await ExecuteToolAsync(userId, fnName, fnArgs, cancellationToken);
                toolExecutions.Add(execution);

                messagesArray.Add(new JsonObject
                {
                    ["role"] = "tool",
                    ["tool_call_id"] = callId,
                    ["name"] = fnName,
                    [AiJsonKeys.Content] = execution.Result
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
                Model = setup.Model
            },
            ToolExecutions = toolExecutions
        };
    }

    private static JsonArray BuildCompletionsMessages(AiChatRequest request, string systemInstructions)
    {
        var messagesArray = new JsonArray
        {
            new JsonObject
            {
                ["role"] = "system",
                [AiJsonKeys.Content] = systemInstructions
            }
        };

        foreach (var msg in request.Messages)
        {
            var node = new JsonObject
            {
                ["role"] = msg.Role,
                [AiJsonKeys.Content] = msg.Content ?? string.Empty
            };
            if (!string.IsNullOrWhiteSpace(msg.ToolCallId))
            {
                node["tool_call_id"] = msg.ToolCallId;
            }
            if (!string.IsNullOrWhiteSpace(msg.Name))
            {
                node["name"] = msg.Name;
            }
            if (msg.ToolCalls is { Count: > 0 })
            {
                var tcArray = new JsonArray();
                foreach (var tc in msg.ToolCalls)
                {
                    tcArray.Add(new JsonObject
                    {
                        ["id"] = tc.Id,
                        ["type"] = tc.Type,
                        [AiJsonKeys.Function] = new JsonObject
                        {
                            ["name"] = tc.Function.Name,
                            ["arguments"] = tc.Function.Arguments
                        }
                    });
                }
                node["tool_calls"] = tcArray;
            }
            messagesArray.Add(node);
        }

        return messagesArray;
    }
}
