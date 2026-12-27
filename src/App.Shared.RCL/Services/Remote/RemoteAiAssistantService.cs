using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services.Remote;

public sealed class RemoteAiAssistantService(IHttpClientFactory http) : IAiAssistantService
{
    private HttpClient Client => http.CreateClient("api");

    public async Task<AiModelsResponse> GetModelsAsync(
        AiModelsRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await Client.PostAsJsonAsync("api/ai/models", request, SharedJson.Info<AiModelsRequest>(), cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var result = await response.Content.ReadFromJsonAsync(SharedJson.Info<AiModelsResponse>(), cancellationToken);
                if (result is { Models.Count: > 0 })
                {
                    return result;
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // The built-in catalog below keeps the picker usable offline.
        }

        return new AiModelsResponse
        {
            Success = false,
            Source = "catalog",
            Models = [.. AiModelCatalog.GetModelsForProvider(request.Provider)],
            Error = Loc.System["Could not reach the server for the provider's model list."]
        };
    }

    public Task<AiTestConnectionResponse> TestConnectionAsync(
        AiTestConnectionRequest request,
        CancellationToken cancellationToken = default) =>
        PostAsync(
            "api/ai/test",
            request,
            message => new AiTestConnectionResponse { Success = false, Message = message },
            cancellationToken);

    public Task<AiChatResponse> SendChatAsync(
        AiChatRequest request,
        CancellationToken cancellationToken = default) =>
        PostAsync(
            "api/ai/chat",
            request,
            error => new AiChatResponse { Success = false, Error = error },
            cancellationToken);

    public Task<AiBulkArchiveConfirmResponse> ConfirmBulkArchiveAsync(
        AiBulkArchiveConfirmRequest request,
        CancellationToken cancellationToken = default) =>
        PostAsync(
            "api/ai/bulk-archive/confirm",
            request,
            error => new AiBulkArchiveConfirmResponse { Success = false, Error = error },
            cancellationToken);

    private async Task<TResponse> PostAsync<TRequest, TResponse>(
        string path,
        TRequest request,
        Func<string, TResponse> failure,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await Client.PostAsJsonAsync(path, request, SharedJson.Info<TRequest>(), cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return failure(await ReadHttpErrorAsync(response, cancellationToken));
            }

            var result = await response.Content.ReadFromJsonAsync(SharedJson.Info<TResponse>(), cancellationToken);
            return result ?? failure(Loc.System["Empty response from server."]);
        }
        catch (Exception ex)
        {
            return failure(ex.Message);
        }
    }

    public async IAsyncEnumerable<AiChatStreamEvent> StreamChatAsync(
        AiChatRequest request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var channel = System.Threading.Channels.Channel.CreateUnbounded<AiChatStreamEvent>();
        _ = ProduceStreamEventsAsync(request, channel.Writer, cancellationToken);

        await foreach (var item in channel.Reader.ReadAllAsync(cancellationToken))
        {
            yield return item;
        }
    }

    private async Task ProduceStreamEventsAsync(
        AiChatRequest request,
        System.Threading.Channels.ChannelWriter<AiChatStreamEvent> writer,
        CancellationToken cancellationToken)
    {
        var emission = new StreamEmissionState();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "api/ai/chat/stream");
            req.Content = JsonContent.Create(request, SharedJson.Info<AiChatRequest>());
            req.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("text/event-stream"));

            using var response = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                await WriteHttpErrorAsync(response, writer, cancellationToken);
                return;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
            await ReadStreamEventsAsync(reader, writer, emission, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled
        }
        catch (Exception ex)
        {
            await WriteStreamFailureAsync(request, writer, ex, emission.EmittedAny, cancellationToken);
        }
        finally
        {
            writer.TryComplete();
        }
    }

    private sealed class StreamEmissionState
    {
        public bool EmittedAny { get; set; }
    }

    private static async Task<string> ReadHttpErrorAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var errorText = await response.Content.ReadAsStringAsync(cancellationToken);
        return string.IsNullOrWhiteSpace(errorText)
            ? $"HTTP {(int)response.StatusCode}: {response.ReasonPhrase}"
            : errorText;
    }

    private static async Task WriteHttpErrorAsync(
        HttpResponseMessage response,
        System.Threading.Channels.ChannelWriter<AiChatStreamEvent> writer,
        CancellationToken cancellationToken)
    {
        var errorText = await ReadHttpErrorAsync(response, cancellationToken);
        writer.TryWrite(new AiChatStreamEvent
        {
            Type = "error",
            Error = errorText
        });
    }

    private static async Task ReadStreamEventsAsync(
        StreamReader reader,
        System.Threading.Channels.ChannelWriter<AiChatStreamEvent> writer,
        StreamEmissionState emission,
        CancellationToken cancellationToken)
    {
        string? line;
        while (!cancellationToken.IsCancellationRequested && (line = await reader.ReadLineAsync(cancellationToken)) is not null)
        {
            if (!line.StartsWith("data: ", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var data = line[6..].Trim();
            if (string.IsNullOrWhiteSpace(data) || data == "[DONE]")
            {
                continue;
            }

            try
            {
                var evt = SharedJson.Deserialize<AiChatStreamEvent>(data);
                if (evt is not null)
                {
                    emission.EmittedAny = true;
                    writer.TryWrite(evt);
                }
            }
            catch
            {
                // Ignore parse errors on partial frames
            }
        }
    }

    private async Task WriteStreamFailureAsync(
        AiChatRequest request,
        System.Threading.Channels.ChannelWriter<AiChatStreamEvent> writer,
        Exception ex,
        bool emittedAny,
        CancellationToken cancellationToken)
    {
        if (emittedAny)
        {
            writer.TryWrite(new AiChatStreamEvent { Type = "error", Error = ex.Message });
            return;
        }

        // Fall back to the non-streaming endpoint.
        var fallback = await SendChatAsync(request, cancellationToken);
        if (fallback.Success && fallback.Message is not null)
        {
            foreach (var tool in fallback.ToolExecutions)
            {
                writer.TryWrite(new AiChatStreamEvent { Type = "tool_end", ToolExecution = tool });
            }

            writer.TryWrite(new AiChatStreamEvent { Type = "delta", Text = fallback.Message.Content });
            writer.TryWrite(new AiChatStreamEvent { Type = "done", Model = fallback.Message.Model });
            return;
        }

        writer.TryWrite(new AiChatStreamEvent { Type = "error", Error = fallback.Error ?? ex.Message });
    }
}
