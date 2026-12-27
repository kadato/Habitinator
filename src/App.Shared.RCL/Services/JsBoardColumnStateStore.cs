using System.Text.Json;

namespace App.Shared.RCL.Services;

/// <summary>
///     Persists per-column board filters in local settings store so the filters survive navigation
///     and reloads. Keyed per account.
/// </summary>
public sealed class JsBoardColumnStateStore : IBoardColumnStateStore
{
    private const string BaseKey = "habitinator.columnFilters.v1";
    private readonly ILocalSettingsStore _localStore;
    private readonly IClientSessionProvider _sessionProvider;

    public JsBoardColumnStateStore(ILocalSettingsStore localStore, IClientSessionProvider sessionProvider)
    {
        _localStore = localStore;
        _sessionProvider = sessionProvider;
    }

    private string GetKey() => LocalFirstRemoteStore.KeyFor(_sessionProvider.Email, BaseKey);

    public async Task<BoardColumnFilterState?> GetAsync(CancellationToken cancellationToken = default)
    {
        await _sessionProvider.WaitForReadyAsync(cancellationToken);
        var raw = _localStore.Read(GetKey());
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            return SharedJson.Deserialize<BoardColumnFilterState>(raw);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task SetAsync(BoardColumnFilterState state, CancellationToken cancellationToken = default)
    {
        await _sessionProvider.WaitForReadyAsync(cancellationToken);
        var json = SharedJson.Serialize(state);
        _localStore.Write(GetKey(), json);
    }
}
