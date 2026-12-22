namespace App.Shared.RCL.Services.Board.Local;

public interface ICurrentUserKeyProvider
{
    bool IsLocalOnly => false;

    Task<string?> GetUserKeyAsync(CancellationToken cancellationToken = default);

    Task<bool> HasAuthAsync(CancellationToken cancellationToken = default);
}

public interface IBoardSyncRequestor
{
    /// <summary>
    ///     Starts the background loop once, after the user signs in. Constructing the
    ///     coordinator must not start network work, so the host calls this explicitly.
    /// </summary>
    void Start();

    void RequestSync(bool notifyOnProgress = true);

    /// <summary>
    ///     Queues a sync that coalesces rapid local edits in <see cref="BoardSyncMode.OnDemand" /> mode
    ///     so a burst of edits wakes the server once instead of on every tap.
    /// </summary>
    void RequestDebouncedSync(bool notifyOnProgress = true) => RequestSync(notifyOnProgress);

    /// <summary>
    ///     Drains and pulls even while the tab or window is hidden. The service worker's
    ///     background sync calls this after connectivity returns. It still respects the
    ///     pause preference and the offline check.
    /// </summary>
    void RequestBackgroundSync();

    /// <summary>Drains pending operations and pulls the mirror now, so reads after a mutation see the mirror.</summary>
    Task SyncNowAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Pauses background pull and drain while the app is hidden or backgrounded.
    ///     The app calls SetActive(true) when it returns to the foreground.
    /// </summary>
    void SetActive(bool active);
}

public interface IBoardLocalStoreLifecycle
{
    Task EnsureStoreReadyAsync(CancellationToken cancellationToken = default);

    Task ClearAllLocalStateAsync(CancellationToken cancellationToken = default);
}

/// <summary>
///     Optional capabilities for a local store shared by more than one process context.
///     The web store raises <see cref="ExternalChange" /> when another tab writes the
///     mirror and <see cref="BackgroundSyncRequested" /> when the service worker wakes it.
/// </summary>
public interface IBoardLocalStoreExternalChanges
{
    event EventHandler? ExternalChange;

    event EventHandler? BackgroundSyncRequested;
}

/// <summary>
///     Optional cross-tab lease around a sync pass. Returning null means another tab
///     holds the lease, so this tab skips the pass instead of draining the same outbox.
///     A host without cross-tab support does not register the provider.
/// </summary>
public interface IBoardSyncLeaseProvider
{
    Task<IAsyncDisposable?> TryAcquireAsync(CancellationToken cancellationToken = default);
}

/// <summary>Outcome of one ordered outbox drain attempt.</summary>
public enum OutboxDrainResult
{
    /// <summary>No operation was due or eligible.</summary>
    None,

    /// <summary>An operation was sent and removed, or resolved by conflict handling.</summary>
    Drained,

    /// <summary>An operation was attempted and recorded as failed. Newer operations may still run.</summary>
    Failed
}

/// <summary>Server prerender has no local store, so the lifecycle methods are no-ops.</summary>
public sealed class NoOpBoardLocalStoreLifecycle : IBoardLocalStoreLifecycle
{
    public Task EnsureStoreReadyAsync(CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task ClearAllLocalStateAsync(CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}

/// <summary>Server prerender has no outbox, so sync requests are no-ops.</summary>
public sealed class NoOpBoardSyncRequestor : IBoardSyncRequestor
{
    public void Start()
    {
    }

    public void RequestSync(bool notifyOnProgress = true)
    {
    }

    public void RequestBackgroundSync()
    {
    }

    public Task SyncNowAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public void SetActive(bool active)
    {
    }
}
