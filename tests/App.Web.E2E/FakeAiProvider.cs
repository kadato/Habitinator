using System.Collections.Concurrent;
using System.Text.Json;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace App.Web.E2E;

/// <summary>
///     A loopback OpenAI-compatible provider. The stream body factory receives the request
///     body, so a test can answer one turn with a tool call and the next with plain text.
/// </summary>
internal sealed class FakeAiProvider : IAsyncDisposable
{
    private const string DefaultReply = "The fake provider says hello.";

    private readonly WebApplication _app;
    private readonly ConcurrentQueue<string> _requests;

    private FakeAiProvider(WebApplication app, string baseUrl, ConcurrentQueue<string> requests)
    {
        _app = app;
        BaseUrl = baseUrl;
        _requests = requests;
    }

    public string BaseUrl { get; }

    public IReadOnlyList<string> Requests => [.. _requests];

    public static Task<FakeAiProvider> StartAsync() => StartAsync(_ => FakeAiSse.Text(DefaultReply));

    public static async Task<FakeAiProvider> StartAsync(Func<string, string> streamBody)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        var requests = new ConcurrentQueue<string>();

        app.MapGet("/v1/models", () => Results.Json(new
        {
            data = new[] { new { id = "mimo-v2.5" } }
        }));
        app.MapPost("/v1/chat/completions", async (HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body);
            var body = await reader.ReadToEndAsync();
            requests.Enqueue(body);

            var isStreaming = body.Contains("\"stream\":true", StringComparison.OrdinalIgnoreCase) ||
                              body.Contains("\"stream\": true", StringComparison.OrdinalIgnoreCase);
            if (isStreaming)
            {
                return Results.Text(streamBody(body), "text/event-stream");
            }

            return Results.Json(new
            {
                choices = new[]
                {
                    new
                    {
                        message = new
                        {
                            role = "assistant",
                            content = DefaultReply
                        }
                    }
                }
            });
        });

        await app.StartAsync();
        var addresses = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses;
        return new FakeAiProvider(app, addresses.First().TrimEnd('/'), requests);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

/// <summary>Builds the server-sent-event frames of a Chat Completions response.</summary>
internal static class FakeAiSse
{
    public static string Text(string text) =>
        Frame(new
        {
            choices = new[]
            {
                new { delta = new { role = "assistant", content = text } }
            }
        }) + Finish("stop");

    public static string ToolCall(string id, string name, string arguments) =>
        Frame(new
        {
            choices = new[]
            {
                new
                {
                    delta = new
                    {
                        tool_calls = new[]
                        {
                            new
                            {
                                index = 0,
                                id,
                                type = "function",
                                function = new { name, arguments }
                            }
                        }
                    }
                }
            }
        }) + Finish("tool_calls");

    private static string Frame(object payload) => "data: " + JsonSerializer.Serialize(payload) + "\n\n";

    private static string Finish(string reason) =>
        $"data: {{\"choices\":[{{\"delta\":{{}},\"finish_reason\":\"{reason}\"}}]}}\n\ndata: [DONE]\n\n";
}
