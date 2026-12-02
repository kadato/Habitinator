using Microsoft.Extensions.Logging;

namespace App.Shared.RCL.Services;

/// <summary>
///     Persists undo entries through the client's local settings store. The key carries the user's
///     email, so signing into another account starts with an empty history.
/// </summary>
public sealed class UndoHistoryStore(
    ILocalSettingsStore localStore,
    IClientSessionProvider session,
    ILogger<UndoHistoryStore> logger) : IUndoHistoryStore
{
    private const string BaseKey = "habitinator.undoHistory.v1";
    private const int MaxGroups = 20;

    public IReadOnlyList<UndoReplayGroup> Load()
    {
        var raw = localStore.Read(Key());
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        try
        {
            return SharedJson.Deserialize<List<UndoReplayGroup>>(raw) ?? [];
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not read the saved undo history. The stack starts empty.");
            return [];
        }
    }

    public void Save(IReadOnlyList<UndoReplayGroup> groups)
    {
        try
        {
            var trimmed = groups.Count > MaxGroups
                ? groups.Skip(groups.Count - MaxGroups).ToList()
                : [.. groups];
            localStore.Write(Key(), SharedJson.Serialize(trimmed));
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not save the undo history.");
        }
    }

    public void Clear()
    {
        try
        {
            localStore.Write(Key(), "[]");
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not clear the undo history.");
        }
    }

    private string Key() => LocalFirstRemoteStore.KeyFor(session.Email, BaseKey);
}
