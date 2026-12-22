namespace App.Shared.RCL.Services.Board.Local;

/// <summary>Controls how often the client talks to the server.</summary>
public enum BoardSyncMode
{
    /// <summary>Live SignalR updates plus background fallback polling.</summary>
    Automatic = 0,

    /// <summary>No background idle polling or always-open SignalR. Syncs on open, on focus, and after edits with a short delay.</summary>
    OnDemand = 1,

    /// <summary>No automatic network calls. Changes stay on this device until Sync now.</summary>
    Paused = 2
}

/// <summary>
/// Persists the user's sync mode choice and mirrors the paused state onto <see cref="BoardSyncStatus"/>.
/// When paused the coordinator makes no automatic network calls and the hub stays
/// disconnected. If you resume automatic sync or choose Sync now, the coordinator syncs once.
/// </summary>
public sealed class BoardSyncPausePreference
{
    public const string StoreKey = "habitinator.sync.paused.v1";
    public const string ModeStoreKey = "habitinator.sync.mode.v1";

    private readonly BoardSyncStatus _status;
    private readonly ILocalSettingsStore _store;
    private BoardSyncMode _mode;

    public BoardSyncPausePreference(BoardSyncStatus status, ILocalSettingsStore store)
    {
        _status = status;
        _store = store;
        _mode = ReadPersistedMode();
        _status.SetPaused(_mode == BoardSyncMode.Paused);
    }

    public event EventHandler<bool>? PausedChanged;

    public event EventHandler<BoardSyncMode>? ModeChanged;

    public BoardSyncMode Mode => _mode;

    public bool IsPaused => _status.IsPaused;

    public bool AllowsLiveHub => _mode == BoardSyncMode.Automatic;

    /// <summary>Reads the persisted sync mode without needing the status singleton.</summary>
    public static BoardSyncMode GetModeIn(ILocalSettingsStore? store)
    {
        if (store is null)
        {
            return BoardSyncMode.Automatic;
        }

        try
        {
            var rawMode = store.Read(ModeStoreKey);
            if (!string.IsNullOrWhiteSpace(rawMode))
            {
                return rawMode switch
                {
                    "on-demand" => BoardSyncMode.OnDemand,
                    "paused" => BoardSyncMode.Paused,
                    _ => BoardSyncMode.Automatic
                };
            }

            return string.Equals(store.Read(StoreKey, "0"), "1", StringComparison.Ordinal)
                ? BoardSyncMode.Paused
                : BoardSyncMode.Automatic;
        }
        catch
        {
            return BoardSyncMode.Automatic;
        }
    }

    /// <summary>Reads the persisted choice without needing the status singleton. A null store reads as unpaused.</summary>
    public static bool IsPausedIn(ILocalSettingsStore? store) =>
        GetModeIn(store) == BoardSyncMode.Paused;

    public void SetPaused(bool paused) =>
        SetMode(paused ? BoardSyncMode.Paused : BoardSyncMode.Automatic);

    public void SetMode(BoardSyncMode mode)
    {
        var previousMode = _mode;
        var wasPaused = _status.IsPaused;
        var isPaused = mode == BoardSyncMode.Paused;
        if (previousMode == mode && wasPaused == isPaused)
        {
            return;
        }

        _mode = mode;
        try
        {
            _store.Write(ModeStoreKey, SerializeMode(mode));
            _store.Write(StoreKey, isPaused ? "1" : "0");
        }
        catch
        {
            // Best effort. The in-memory flag still takes effect for this session.
        }

        _status.SetPaused(isPaused);
        if (!isPaused)
        {
            _status.SetProblem(null);
        }

        if (wasPaused != isPaused)
        {
            PausedChanged?.Invoke(this, isPaused);
        }

        if (previousMode != mode)
        {
            ModeChanged?.Invoke(this, mode);
        }
    }

    private BoardSyncMode ReadPersistedMode() => GetModeIn(_store);

    private static string SerializeMode(BoardSyncMode mode) => mode switch
    {
        BoardSyncMode.OnDemand => "on-demand",
        BoardSyncMode.Paused => "paused",
        _ => "automatic"
    };
}
