using System.Net;
using System.Text;

namespace App.Web.IntegrationTests;

internal sealed class MockAiHttpClientFactory : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(new MockAiHttpMessageHandler());
}

internal sealed class MockAiHttpMessageHandler : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await Task.Delay(15, cancellationToken);

        var content = request.Content is not null
            ? await request.Content.ReadAsStringAsync(cancellationToken)
            : string.Empty;

        var url = request.RequestUri?.ToString() ?? string.Empty;

        if (request.Method == HttpMethod.Get
            && url.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
        {
            // Two ids: one the built-in catalog knows and one that only the provider lists.
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"data":[{"id":"mimo-v2.5"},{"id":"new-provider-model"}]}""",
                    Encoding.UTF8,
                    "application/json")
            };
        }

        var isTest = content.Contains("Hello! Please reply with 'OK'", StringComparison.OrdinalIgnoreCase);
        var isResponses = url.Contains("/responses", StringComparison.OrdinalIgnoreCase) ||
                          content.Contains("muse-", StringComparison.OrdinalIgnoreCase);
        var isStreaming = content.Contains("\"stream\":true", StringComparison.OrdinalIgnoreCase) ||
                          content.Contains("\"stream\": true", StringComparison.OrdinalIgnoreCase);

        string responseJson;
        string contentType = "application/json";

        if (isStreaming)
        {
            contentType = "text/event-stream";
            if (isTest)
            {
                responseJson = isResponses
                    ? """
                      data: {"type":"response.output_text.delta","delta":"OK"}

                      data: {"type":"response.completed","response":{"output":[{"type":"message","content":[{"type":"output_text","text":"OK"}]}],"usage":{"input_tokens":1,"output_tokens":1}}}

                      """
                    : """
                      data: {"choices":[{"delta":{"role":"assistant","content":"OK"}}]}

                      data: {"choices":[{"delta":{},"finish_reason":"stop"}]}

                      data: [DONE]

                      """;
            }
            else if (isResponses)
            {
                responseJson = content.Contains("function_call_output", StringComparison.OrdinalIgnoreCase)
                    ? """
                      data: {"type":"response.output_text.delta","delta":"You have Habit on your board."}

                      data: {"type":"response.completed","response":{"output":[{"type":"message","content":[{"type":"output_text","text":"You have Habit on your board."}]}],"usage":{"input_tokens":1,"output_tokens":1}}}

                      """
                    : """
                      data: {"type":"response.output_item.added","output_index":0,"item":{"id":"item_stream_1","type":"function_call","call_id":"call_stream_1","name":"get_board_summary","arguments":""}}

                      data: {"type":"response.function_call_arguments.delta","output_index":0,"item_id":"item_stream_1","delta":"{}"}

                      data: {"type":"response.output_item.done","output_index":0,"item":{"id":"item_stream_1","type":"function_call","call_id":"call_stream_1","name":"get_board_summary","arguments":"{}"}}

                      data: {"type":"response.completed","response":{"output":[{"type":"function_call","call_id":"call_stream_1","name":"get_board_summary","arguments":"{}"}],"usage":{"input_tokens":1,"output_tokens":1}}}

                      """;
            }
            else
            {
                responseJson = content.Contains("\"role\":\"tool\"", StringComparison.OrdinalIgnoreCase) ||
                               content.Contains("\"role\": \"tool\"", StringComparison.OrdinalIgnoreCase)
                    ? """
                      data: {"choices":[{"delta":{"role":"assistant","content":"You have Habit on your board."}}]}

                      data: {"choices":[{"delta":{},"finish_reason":"stop"}]}

                      data: [DONE]

                      """
                    : """
                      data: {"choices":[{"delta":{"role":"assistant","tool_calls":[{"index":0,"id":"call_stream_1","type":"function","function":{"name":"get_board_summary","arguments":"{}"}}]}}]}

                      data: {"choices":[{"delta":{},"finish_reason":"tool_calls"}]}

                      data: [DONE]

                      """;
            }
        }
        else if (isResponses)
        {
            if (isTest)
            {
                responseJson = "{\"output\":[{\"type\":\"message\",\"role\":\"assistant\",\"content\":\"OK\"}]}";
            }
            else if (content.Contains("function_call_output", StringComparison.OrdinalIgnoreCase))
            {
                var habitName = ExtractHabitName(content);
                responseJson = "{\"output\":[{\"type\":\"message\",\"role\":\"assistant\",\"content\":\"You have " + habitName + " on your board.\"}]}";
            }
            else
            {
                responseJson = "{\"output\":[{\"type\":\"function_call\",\"call_id\":\"call_muse_test_1\",\"name\":\"get_board_summary\",\"arguments\":\"{}\"}]}";
            }
        }
        else
        {
            if (isTest)
            {
                responseJson = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"OK\"}}]}";
            }
            else if (content.Contains("\"role\":\"tool\"", StringComparison.OrdinalIgnoreCase) ||
                     content.Contains("\"role\": \"tool\"", StringComparison.OrdinalIgnoreCase))
            {
                var habitName = ExtractHabitName(content);
                responseJson = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"You have " + habitName + " on your board.\"}}]}";
            }
            else
            {
                responseJson = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":null,\"tool_calls\":[{\"id\":\"call_mimo_test_1\",\"type\":\"function\",\"function\":{\"name\":\"get_board_summary\",\"arguments\":\"{}\"}}]}}]}";
            }
        }

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(responseJson, Encoding.UTF8, contentType)
        };
    }

    private static string ExtractHabitName(string content)
    {
        if (content.Contains("Meditation", StringComparison.OrdinalIgnoreCase))
        {
            return "Daily Morning Meditation";
        }

        if (content.Contains("Reading", StringComparison.OrdinalIgnoreCase))
        {
            return "Evening Reading";
        }

        return "Habit";
    }
}
