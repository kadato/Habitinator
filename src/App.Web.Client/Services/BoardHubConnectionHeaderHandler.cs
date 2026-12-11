using System.Net;

using Microsoft.JSInterop;

namespace App.Web.Client.Services;

/// <summary>
///     Attaches the browser tab's SignalR connection id to mutating API requests so
///     <c>BoardHubFanout</c> can exclude the originating tab via <c>GroupExcept</c>.
///     Also expires the local session on a 401, so sync stops retrying against a
///     rejected cookie and the UI returns to sign-in. Mirrors the MAUI handler.
/// </summary>
#pragma warning disable CA1812 // Instantiated via DI HttpClientFactory handler pipeline.
internal sealed class BoardHubConnectionHeaderHandler(IJSRuntime js, WasmAuthenticationStateProvider authenticationState)
    : DelegatingHandler
{
    private const string ConnectionIdHeader = "X-Board-Hub-Connection-Id";

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "String JS interop return value is primitive and trim-safe.")]
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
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

        var response = await base.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await authenticationState.ExpireSessionAsync();
        }

        return response;
    }

    private static bool IsMutation(HttpMethod method) =>
        method == HttpMethod.Post
        || method == HttpMethod.Put
        || method == HttpMethod.Patch
        || method == HttpMethod.Delete;
}
