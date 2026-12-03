using System.Net;

using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services.Remote;

/// <summary>Manages the read-only calendar feed URL. The server returns the URL only on create or rotate.</summary>
public interface ICalendarFeedClientService
{
    Task<CalendarFeedStatusDto> GetStatusAsync(CancellationToken cancellationToken = default);

    Task<CalendarFeedTokenDto> CreateAsync(CancellationToken cancellationToken = default);

    Task<bool> RevokeAsync(CancellationToken cancellationToken = default);
}

public sealed class RemoteCalendarFeedService(IHttpClientFactory http) : ICalendarFeedClientService
{
    private HttpClient Client => http.CreateClient("api");

    public async Task<CalendarFeedStatusDto> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        using var res = await Client.GetAsync("api/calendar-feed/", cancellationToken);
        await EnsureSuccessAsync(res, cancellationToken);
        return await res.Content.ReadFromJsonAsync(SharedJson.Info<CalendarFeedStatusDto>(), cancellationToken)
               ?? throw new InvalidOperationException("Empty calendar feed status response.");
    }

    public async Task<CalendarFeedTokenDto> CreateAsync(CancellationToken cancellationToken = default)
    {
        using var res = await Client.PostAsync("api/calendar-feed/", content: null, cancellationToken);
        await EnsureSuccessAsync(res, cancellationToken);
        return await res.Content.ReadFromJsonAsync(SharedJson.Info<CalendarFeedTokenDto>(), cancellationToken)
               ?? throw new InvalidOperationException("Empty calendar feed response.");
    }

    public async Task<bool> RevokeAsync(CancellationToken cancellationToken = default)
    {
        using var res = await Client.DeleteAsync("api/calendar-feed/", cancellationToken);
        if (res.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        await EnsureSuccessAsync(res, cancellationToken);
        return true;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage res, CancellationToken cancellationToken)
    {
        if (res.IsSuccessStatusCode)
        {
            return;
        }

        if (res.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new InvalidOperationException(Loc.System["Sign in first, then try again."]);
        }

        var body = await res.Content.ReadAsStringAsync(cancellationToken);
        if (body.Length > 500)
        {
            body = body[..500];
        }

        throw new HttpRequestException(
            $"Calendar feed request failed ({(int)res.StatusCode}). {body}".Trim());
    }
}
