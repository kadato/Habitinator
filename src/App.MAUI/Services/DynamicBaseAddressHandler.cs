namespace App.MAUI.Services;

/// <summary>
///     Rewrites outgoing API requests against the current <see cref="MauiApiEndpointOptions.BaseUrlWithTrailingSlash" />
///     so changing the configured server URL takes effect immediately without restarting the app.
/// </summary>
public sealed partial class DynamicBaseAddressHandler(MauiApiEndpointOptions api) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        if (request.RequestUri is not null)
        {
            var currentBase = new Uri(api.BaseUrlWithTrailingSlash, UriKind.Absolute);
            if (!request.RequestUri.IsAbsoluteUri)
            {
                request.RequestUri = new Uri(currentBase, request.RequestUri);
            }
            else if (!currentBase.IsBaseOf(request.RequestUri))
            {
                if (api.TryMakeRelativeToKnownBase(request.RequestUri, out var relative) && relative is not null)
                {
                    request.RequestUri = new Uri(currentBase, relative);
                }
                else
                {
                    var pathAndQuery = request.RequestUri.PathAndQuery.TrimStart('/');
                    request.RequestUri = new Uri(currentBase, pathAndQuery);
                }
            }
        }

        return base.SendAsync(request, cancellationToken);
    }
}
