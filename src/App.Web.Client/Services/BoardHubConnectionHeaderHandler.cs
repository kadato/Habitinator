using Microsoft.JSInterop;

namespace App.Web.Client.Services;

/// <summary>
///     Attaches the browser tab's SignalR connection id to mutating API requests so
///     <c>BoardHubFanout</c> can exclude the originating tab via <c>GroupExcept</c>.
/// </summary>
#pragma warning disable CA1812 // Instantiated via DI HttpClientFactory handler pipeline.
internal sealed class BoardHubConnectionHeaderHandler(IJSRuntime js) : DelegatingHandler
{
    private const string ConnectionIdHeader = "X-Board-Hub-Connection-Id";

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "String JS interop return value is primitive and trim-safe.")]
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (IsMutation(request.Method) && js is IJSInProcessRuntime syncJs)
        {
            try
            {
                var connectionId = syncJs.Invoke<string?>("HabitinatorBoardHub.getConnectionId");
                if (!string.IsNullOrWhiteSpace(connectionId))
                {
                    request.Headers.TryAddWithoutValidation(ConnectionIdHeader, connectionId);
                }
            }
            catch
            {
                // The hub may not be connected yet, for example, when offline or paused.
            }
        }

        return base.SendAsync(request, cancellationToken);
    }

    private static bool IsMutation(HttpMethod method) =>
        method == HttpMethod.Post
        || method == HttpMethod.Put
        || method == HttpMethod.Patch
        || method == HttpMethod.Delete;
}
