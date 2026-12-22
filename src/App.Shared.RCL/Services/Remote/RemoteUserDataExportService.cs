using System.Net;
using System.Text.Json;

using Microsoft.Extensions.DependencyInjection;

namespace App.Shared.RCL.Services.Remote;

public sealed class RemoteUserDataExportService : IUserDataExportService
{
    private const string LastExportKey = "habitinator_export_last_v1";
    private const string LastExportTsKey = "habitinator_export_last_v1_ts";

    private readonly IHttpClientFactory _http;
    private readonly ILocalSettingsStore? _localStore;
    private readonly IClientSessionProvider? _session;
    private readonly IServiceProvider? _services;

    public RemoteUserDataExportService(
        IHttpClientFactory http,
        ILocalSettingsStore? localStore = null,
        IClientSessionProvider? session = null,
        IServiceProvider? services = null)
    {
        _http = http;
        _localStore = localStore;
        _session = session;
        _services = services;
    }

    private HttpClient Client => _http.CreateClient("api");

    public async Task<UserDataExportDto> ExportAsync(CancellationToken cancellationToken = default)
    {
        if (_session?.IsLocalOnly == true)
        {
            var local = await ExportLocallyAsync(cancellationToken);
            SaveLastExport(local);
            return local;
        }

        using var res = await Client.GetAsync("api/account/export", cancellationToken);
        if (res.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new InvalidOperationException(Loc.System["Sign in first, then try again."]);
        }

        res.EnsureSuccessStatusCode();
        var dto = await res.Content.ReadFromJsonAsync(SharedJson.Info<UserDataExportDto>(), cancellationToken)
               ?? throw new InvalidOperationException("Empty response from the export API.");
        SaveLastExport(dto);
        return dto;
    }

    public bool TryGetCachedExport(out UserDataExportDto? dto, out DateTimeOffset? exportedAt)
    {
        dto = null;
        exportedAt = null;
        if (_localStore is null)
        {
            return false;
        }

        try
        {
            var raw = _localStore.Read(LastExportKey);
            if (string.IsNullOrEmpty(raw))
            {
                return false;
            }

            dto = SharedJson.Deserialize<UserDataExportDto>(raw);
            var tsRaw = _localStore.Read(LastExportTsKey);
            if (DateTimeOffset.TryParse(tsRaw, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var ts))
            {
                exportedAt = ts;
            }
            else
            {
                exportedAt = null;
            }

            return dto is not null;
        }
        catch
        {
            // Corrupt cache reads as a miss. Next export overwrites it.
            return false;
        }
    }

    private async Task<UserDataExportDto> ExportLocallyAsync(CancellationToken cancellationToken)
    {
        if (_services is null)
        {
            throw new InvalidOperationException(Loc.Settings["The export could not be loaded."]);
        }

        try
        {
            if (_services.GetService<LocalUserDataExportService>() is { } direct)
            {
                return await direct.ExportAsync(cancellationToken);
            }
        }
        catch (InvalidOperationException)
        {
            // Singleton hosts such as MAUI resolve scoped LocalUserDataExportService inside a scope.
        }

        await using var scope = _services.CreateAsyncScope();
        var scoped = scope.ServiceProvider.GetRequiredService<LocalUserDataExportService>();
        return await scoped.ExportAsync(cancellationToken);
    }

    private void SaveLastExport(UserDataExportDto dto)
    {
        if (_localStore is null)
        {
            return;
        }

        try
        {
            _localStore.Write(LastExportKey, SharedJson.Serialize(dto));
            _localStore.Write(LastExportTsKey, DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        }
        catch
        {
            // Best effort. Export download still works.
        }
    }
}
