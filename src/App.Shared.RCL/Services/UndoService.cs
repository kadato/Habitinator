using App.Shared.RCL.Components;

using Microsoft.Extensions.Logging;

using MudBlazor;

namespace App.Shared.RCL.Services;

public sealed class UndoService(
    ISnackbar snackbar,
    INotificationSettingsService settingsService,
    INotificationSettingsRules notificationRules,
    ILogger<UndoService> logger,
    IUndoHistoryStore? historyStore = null,
    IClientSessionProvider? session = null) : IUndoService, IDisposable
{
    private const string UndoSnackbarKeyPrefix = "habitinator-undo";
    private const string RedoSnackbarKeyPrefix = "habitinator-redo";

    private readonly List<UndoAction> _undoStack = [];
    private readonly List<RedoEntry> _redoStack = [];
    private readonly List<UndoReplayGroup> _pendingGroups = historyStore?.Load().ToList() ?? [];
    private readonly ISnackbar _snackbar = snackbar;
    private readonly INotificationSettingsService _settingsService = settingsService;
    private readonly INotificationSettingsRules _notificationRules = notificationRules;
    private readonly ILogger<UndoService> _logger = logger;
    private readonly IUndoHistoryStore? _historyStore = historyStore;
    private readonly IClientSessionProvider? _session = session;

    private List<BatchAction>? _currentBatch;
    private HashSet<string>? _currentBatchKeys;
    private string? _currentBatchDescription;
    private Func<UndoReplayRecord, bool, CancellationToken, Task<bool>>? _replayHandler;
    private bool _historyLoaded;
    private bool _sessionSubscribed;
    private string? _lastSessionEmail = session?.Email;
    private int _undoingCount;
    private readonly SemaphoreSlim _undoLock = new(1, 1);

    public bool IsUndoing => _undoingCount > 0;
    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public string? LastActionDescription => _undoStack.Count > 0 ? _undoStack[^1].Description : null;
    public string? LastRedoDescription => _redoStack.Count > 0 ? _redoStack[^1].Description : null;

    public IReadOnlyList<UndoHistoryEntry> UndoHistory
    {
        get
        {
            var entries = new List<UndoHistoryEntry>(_undoStack.Count);
            for (var i = _undoStack.Count - 1; i >= 0; i--)
            {
                entries.Add(new UndoHistoryEntry(_undoStack[i].Id, _undoStack[i].Description));
            }

            return entries;
        }
    }

    public IReadOnlyList<UndoHistoryEntry> RedoHistory
    {
        get
        {
            var entries = new List<UndoHistoryEntry>(_redoStack.Count);
            for (var i = _redoStack.Count - 1; i >= 0; i--)
            {
                entries.Add(new UndoHistoryEntry(_redoStack[i].Id, _redoStack[i].Description));
            }

            return entries;
        }
    }

    public event EventHandler? OnStateChanged;
    public event EventHandler? OnUndoPerformed;
    public event EventHandler? OnRedoPerformed;

    public Guid RegisterUndo(string description, Func<Task> undoFunc)
    {
        return PushUndo(description, undoFunc, null, []);
    }

    public Guid RegisterUndo(string description, Func<Task> undoFunc, IReadOnlyCollection<string> conflictKeys)
    {
        return PushUndo(description, undoFunc, null, conflictKeys);
    }

    public Guid RegisterUndo(string description, Func<Task> undoFunc, Func<Task> redoFunc, IReadOnlyCollection<string> conflictKeys)
    {
        return PushUndo(description, undoFunc, redoFunc, conflictKeys);
    }

    public Guid RegisterUndo(
        string description,
        Func<Task> undoFunc,
        Func<Task> redoFunc,
        IReadOnlyCollection<string> conflictKeys,
        UndoReplayGroup replayGroup)
    {
        return PushUndo(description, undoFunc, redoFunc, conflictKeys, replayGroup);
    }

    public void AttachReplayHandler(Func<UndoReplayRecord, bool, CancellationToken, Task<bool>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _replayHandler = handler;
        EnsureSessionSubscription();
        if (_session is not null
            && !string.Equals(_session.Email, _lastSessionEmail, StringComparison.Ordinal))
        {
            ReloadPersistedGroups();
        }
        else
        {
            RestorePersistedGroups();
        }
    }

    private Guid PushUndo(
        string description,
        Func<Task> undoFunc,
        Func<Task>? redoFunc,
        IReadOnlyCollection<string> conflictKeys,
        UndoReplayGroup? replayGroup = null)
    {
        if (IsUndoing)
        {
            return Guid.Empty;
        }

        if (_currentBatch is { } batch)
        {
            batch.Add(new BatchAction(undoFunc, redoFunc, replayGroup));
            if (conflictKeys.Count > 0)
            {
                _currentBatchKeys ??= [];
                _currentBatchKeys.UnionWith(conflictKeys);
            }

            return Guid.Empty;
        }

        // A new change clears the redo stack, because redoing an old change would overwrite it.
        DismissRedoSnackbars();
        _redoStack.Clear();

        var action = new UndoAction(description, undoFunc, redoFunc, conflictKeys, replayGroup);
        action.SnackbarKey = $"{UndoSnackbarKeyPrefix}-{action.Id:N}";

        _undoStack.Add(action);
        PersistUndoStack();
        OnStateChanged?.Invoke(this, EventArgs.Empty);
        _ = ShowUndoSnackbarAsync(action);
        return action.Id;
    }

    public IDisposable BeginBatch(string description)
    {
        return new UndoBatch(this, description);
    }

    private void StartBatch(string description)
    {
        _currentBatch = [];
        _currentBatchKeys = null;
        _currentBatchDescription = description;
    }

    private void EndBatch()
    {
        if (_currentBatch is null)
        {
            return;
        }

        var batch = _currentBatch;
        var keys = _currentBatchKeys;
        var desc = _currentBatchDescription ?? "Multiple actions";
        _currentBatch = null;
        _currentBatchKeys = null;
        _currentBatchDescription = null;

        if (batch.Count > 0)
        {
            Func<Task>? redo = batch.TrueForAll(a => a.RedoFunc is not null)
                ? async () =>
                {
                    // Redo in the order the changes happened.
                    foreach (var batchAction in batch)
                    {
                        await batchAction.RedoFunc!();
                    }
                }
            : null;

            UndoReplayGroup? replay = batch.TrueForAll(a => a.ReplayGroup is not null)
                ? new UndoReplayGroup(
                    desc,
                    [.. batch.SelectMany(a => a.ReplayGroup!.Records)])
                : null;

            PushUndo(desc, async () =>
            {
                // Undo in reverse so each inverse sees the state its change produced.
                for (var i = batch.Count - 1; i >= 0; i--)
                {
                    await batch[i].UndoFunc();
                }
            }, redo, keys is null ? [] : [.. keys], replay);
        }
    }

    public Task UndoAsync() => UndoAsync(null);

    public Task UndoAsync(Guid actionId) => UndoAsync((Guid?)actionId);

    private async Task UndoAsync(Guid? actionId)
    {
        if (_undoStack.Count == 0)
        {
            return;
        }

        await _undoLock.WaitAsync();
        List<UndoAction>? undone = null;
        try
        {
            var toUndo = SelectActionsToUndo(actionId);
            if (toUndo is null)
            {
                return;
            }

            undone = await ExecuteUndoAsync(toUndo);
        }
        finally
        {
            _undoLock.Release();
            if (undone is not null)
            {
                foreach (var action in undone)
                {
                    DismissSnackbar(action);
                }
            }

            OnStateChanged?.Invoke(this, EventArgs.Empty);
        }

        if (undone is { Count: > 0 } && _redoStack.Count > 0 && _redoStack[^1].Id == undone[^1].Id)
        {
            _ = ShowRedoSnackbarAsync(_redoStack[^1]);
        }
    }

    public Task RedoAsync() => RedoAsync(null);

    public Task RedoAsync(Guid actionId) => RedoAsync((Guid?)actionId);

    private async Task RedoAsync(Guid? actionId)
    {
        if (_redoStack.Count == 0)
        {
            return;
        }

        await _undoLock.WaitAsync();
        List<RedoEntry>? redone = null;
        try
        {
            var toRedo = SelectEntriesToRedo(actionId);
            if (toRedo is null)
            {
                return;
            }

            redone = await ExecuteRedoAsync(toRedo);
        }
        finally
        {
            _undoLock.Release();
            if (redone is not null)
            {
                foreach (var entry in redone)
                {
                    DismissRedoSnackbar(entry);
                }
            }

            OnStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private List<UndoAction>? SelectActionsToUndo(Guid? actionId)
    {
        var index = actionId is null
            ? _undoStack.Count - 1
            : _undoStack.FindIndex(a => a.Id == actionId);

        if (index < 0)
        {
            return null;
        }

        var target = _undoStack[index];
        if (actionId is null)
        {
            // LIFO: the newest action has nothing newer to reconcile with.
            return [target];
        }

        // Undoing an older action out of order: any newer action that may touch the same state must
        // be undone first, newest first, so the target's inverse applies to a consistent snapshot.
        // Newer actions with disjoint keys stay pending, their own reverts remain valid.
        var toUndo = new List<UndoAction>();
        for (var i = _undoStack.Count - 1; i > index; i--)
        {
            var newer = _undoStack[i];
            if (MayConflict(target, newer))
            {
                toUndo.Add(newer);
            }
        }

        toUndo.Add(target);
        return toUndo;
    }

    /// <summary>
    ///     Redo entries run from the most recently undone to the selected one, because each later
    ///     undo was applied on top of the earlier reversions.
    /// </summary>
    private List<RedoEntry>? SelectEntriesToRedo(Guid? actionId)
    {
        var index = actionId is null
            ? _redoStack.Count - 1
            : _redoStack.FindIndex(e => e.Id == actionId);

        if (index < 0)
        {
            return null;
        }

        var toRedo = new List<RedoEntry>();
        for (var i = _redoStack.Count - 1; i >= index; i--)
        {
            toRedo.Add(_redoStack[i]);
        }

        return toRedo;
    }

    private static bool MayConflict(UndoAction a, UndoAction b)
    {
        if (a.ConflictKeys.Count == 0 || b.ConflictKeys.Count == 0)
        {
            // Unknown scope: assume it may touch anything so we never undo out of order against it.
            return true;
        }

        return a.ConflictKeys.Any(ka => b.ConflictKeys.Any(kb =>
            ka == kb
            || ka.StartsWith(kb + ":", StringComparison.Ordinal)
            || kb.StartsWith(ka + ":", StringComparison.Ordinal)));
    }

    private async Task<List<UndoAction>?> ExecuteUndoAsync(List<UndoAction> toUndo)
    {
        Interlocked.Increment(ref _undoingCount);
        var executed = new List<UndoAction>();
        try
        {
            foreach (var action in toUndo)
            {
                await action.UndoFunc();
                executed.Add(action);
            }

            foreach (var action in toUndo)
            {
                _undoStack.Remove(action);
            }

            RecordRedo(toUndo);
            PersistUndoStack();
            OnUndoPerformed?.Invoke(this, EventArgs.Empty);
            return toUndo;
        }
        catch (UndoConflictException)
        {
            foreach (var action in executed)
            {
                _undoStack.Remove(action);
            }

            if (executed.Count < toUndo.Count)
            {
                // A persisted entry whose item no longer matches is stale. Drop it instead of
                // leaving a button that can never apply.
                _undoStack.Remove(toUndo[executed.Count]);
            }

            RecordRedo(executed);
            PersistUndoStack();
            _ = ShowHistoryUnavailableAsync();
            return executed.Count > 0 ? executed : null;
        }
        catch (Exception ex)
        {
            // The already-undone prefix must not be re-applied on retry, or the same change
            // would be reverted twice. Drop it from the stack. Only the failed action stays.
            foreach (var action in executed)
            {
                _undoStack.Remove(action);
            }

            RecordRedo(executed);
            PersistUndoStack();
            _logger.LogWarning(ex, "Undo failed after {ExecutedCount} completed actions. The failed action remains on the undo stack.", executed.Count);
            return executed.Count > 0 ? executed : null;
        }
        finally
        {
            Interlocked.Decrement(ref _undoingCount);
        }
    }

    private void RecordRedo(List<UndoAction> undone)
    {
        // A group belongs on the redo stack only when every inverse can be reapplied.
        if (undone.Count == 0 || undone.Exists(a => a.RedoFunc is null))
        {
            return;
        }

        _redoStack.Add(new RedoEntry(undone[^1].Description, [.. undone]));
    }

    private async Task<List<RedoEntry>> ExecuteRedoAsync(List<RedoEntry> toRedo)
    {
        Interlocked.Increment(ref _undoingCount);
        var completed = new List<RedoEntry>();
        try
        {
            foreach (var entry in toRedo)
            {
                // The recorded actions follow undo order. Redo them in the opposite order.
                for (var i = entry.Actions.Count - 1; i >= 0; i--)
                {
                    await entry.Actions[i].RedoFunc!();
                }

                completed.Add(entry);
            }
        }
        catch (UndoConflictException)
        {
            if (completed.Count < toRedo.Count)
            {
                var failed = toRedo[completed.Count];
                _redoStack.Remove(failed);
                DismissRedoSnackbar(failed);
            }

            _ = ShowHistoryUnavailableAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Redo failed after {CompletedCount} completed actions. The failed action stays on the redo stack.", completed.Count);
        }
        finally
        {
            foreach (var entry in completed)
            {
                _redoStack.Remove(entry);
                for (var i = entry.Actions.Count - 1; i >= 0; i--)
                {
                    _undoStack.Add(entry.Actions[i]);
                }
            }

            Interlocked.Decrement(ref _undoingCount);
        }

        if (completed.Count > 0)
        {
            PersistUndoStack();
            OnRedoPerformed?.Invoke(this, EventArgs.Empty);
        }

        return completed;
    }

    private async Task ReplayGroupAsync(UndoReplayGroup group, bool redo)
    {
        var handler = _replayHandler ?? throw new UndoConflictException();
        if (redo)
        {
            foreach (var record in group.Records)
            {
                if (!await handler(record, true, CancellationToken.None))
                {
                    throw new UndoConflictException();
                }
            }
        }
        else
        {
            for (var i = group.Records.Count - 1; i >= 0; i--)
            {
                if (!await handler(group.Records[i], false, CancellationToken.None))
                {
                    throw new UndoConflictException();
                }
            }
        }
    }

    private void RestorePersistedGroups()
    {
        if (_historyLoaded || _replayHandler is null)
        {
            return;
        }

        _historyLoaded = true;
        if (_pendingGroups.Count == 0)
        {
            return;
        }

        var restored = new List<UndoAction>(_pendingGroups.Count);
        foreach (var group in _pendingGroups)
        {
            if (group.Records.Count > 0)
            {
                restored.Add(new UndoAction(
                    group.Description,
                    () => ReplayGroupAsync(group, redo: false),
                    () => ReplayGroupAsync(group, redo: true),
                    [],
                    group));
            }
        }

        _pendingGroups.Clear();
        if (restored.Count == 0)
        {
            return;
        }

        // Persisted entries are older than anything the current session created.
        _undoStack.InsertRange(0, restored);
        OnStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void PersistUndoStack()
    {
        if (_historyStore is null)
        {
            return;
        }

        _historyStore.Save(
        [
            .. _undoStack
                .Where(a => a.ReplayGroup is not null)
                .Select(a => a.ReplayGroup!)
        ]);
    }

    private void EnsureSessionSubscription()
    {
        if (_session is null || _sessionSubscribed)
        {
            return;
        }

        _sessionSubscribed = true;
        _session.Changed += OnSessionChanged;
    }

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        var email = _session?.Email;
        if (string.Equals(email, _lastSessionEmail, StringComparison.Ordinal))
        {
            return;
        }

        // The previous account's history must not follow the next sign-in.
        foreach (var action in _undoStack)
        {
            DismissSnackbar(action);
        }

        DismissRedoSnackbars();
        _undoStack.Clear();
        _redoStack.Clear();
        ReloadPersistedGroups();
        OnStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ReloadPersistedGroups()
    {
        _lastSessionEmail = _session?.Email;
        _pendingGroups.Clear();
        if (_historyStore is not null)
        {
            _pendingGroups.AddRange(_historyStore.Load());
        }

        _historyLoaded = false;
        RestorePersistedGroups();
    }

    private Task ShowUndoSnackbarAsync(UndoAction action)
    {
        return ShowHistorySnackbarAsync(
            action.Description,
            "Undo",
            Icons.Material.Filled.Undo,
            () => UndoAsync(action.Id),
            action.SnackbarKey,
            () => _undoStack.Contains(action));
    }

    private Task ShowRedoSnackbarAsync(RedoEntry entry)
    {
        return ShowHistorySnackbarAsync(
            entry.Description,
            "Redo",
            Icons.Material.Filled.Redo,
            () => RedoAsync(entry.Id),
            RedoSnackbarKey(entry),
            () => _redoStack.Contains(entry));
    }

    private async Task ShowHistorySnackbarAsync(
        string description,
        string actionLabel,
        string actionIcon,
        Func<Task> action,
        string? snackbarKey,
        Func<bool> stillValid)
    {
        try
        {
            var settings = await _settingsService.GetAsync(CancellationToken.None);
            if (!stillValid())
            {
                // The user moved on before the toast appeared. A stale action button would mislead.
                return;
            }

            var ms = _notificationRules.UndoVisibleStateDurationMs(settings.ToastDuration);

            Snackbar? toast = null;
            toast = _snackbar.Add<UndoToastContent>(
                new Dictionary<string, object>
                {
                    [nameof(UndoToastContent.Description)] = description,
                    [nameof(UndoToastContent.ActionLabel)] = actionLabel,
                    [nameof(UndoToastContent.ActionIcon)] = actionIcon,
                    [nameof(UndoToastContent.OnAction)] = new Func<Task>(async () =>
                    {
                        await action();
                        toast?.ForceClose();
                    }),
                    [nameof(UndoToastContent.OnDismiss)] = new Func<Task>(() =>
                    {
                        toast?.ForceClose();
                        return Task.CompletedTask;
                    }),
                },
                Severity.Normal,
                config =>
                {
                    AppSnackbar.Configure(config, ms);
                    config.SnackbarTypeClass = $"{AppSnackbar.ToastTypeClass} undo-toast";
                },
                snackbarKey);
        }
        catch (Exception ex)
        {
            // The toast is best effort. A failure leaves the action on its stack.
            _logger.LogDebug(ex, "Failed to show the {ActionLabel} snackbar.", actionLabel);
        }
    }

    private async Task ShowHistoryUnavailableAsync()
    {
        try
        {
            var settings = await _settingsService.GetAsync(CancellationToken.None);
            var ms = _notificationRules.VisibleStateDurationMs(settings.ToastDuration);
            AppSnackbar.AddMessage(
                _snackbar,
                Loc.System["That change can no longer be undone."],
                ms,
                Severity.Info);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to show the stale history message.");
        }
    }

    private static string RedoSnackbarKey(RedoEntry entry) => $"{RedoSnackbarKeyPrefix}-{entry.Id:N}";

    private void DismissSnackbar(UndoAction action)
    {
        if (action.SnackbarKey is not null)
        {
            DismissSnackbar(action.SnackbarKey);
        }
    }

    private void DismissSnackbar(string snackbarKey)
    {
        try
        {
            _snackbar.RemoveByKey(snackbarKey);
        }
        catch (Exception ex)
        {
            // Best-effort dismissal
            _logger.LogDebug(ex, "Failed to dismiss a history snackbar.");
        }
    }

    private void DismissRedoSnackbar(RedoEntry entry)
    {
        DismissSnackbar(RedoSnackbarKey(entry));
    }

    private void DismissRedoSnackbars()
    {
        foreach (var entry in _redoStack)
        {
            DismissRedoSnackbar(entry);
        }
    }

    private sealed class UndoAction(
        string description,
        Func<Task> undoFunc,
        Func<Task>? redoFunc,
        IReadOnlyCollection<string> conflictKeys,
        UndoReplayGroup? replayGroup)
    {
        public Guid Id { get; } = Guid.NewGuid();
        public string Description => description;
        public Func<Task> UndoFunc => undoFunc;
        public Func<Task>? RedoFunc => redoFunc;
        public IReadOnlyCollection<string> ConflictKeys => conflictKeys;
        public UndoReplayGroup? ReplayGroup => replayGroup;
        public string? SnackbarKey { get; set; }
    }

    private sealed class RedoEntry(string description, List<UndoAction> actions)
    {
        public string Description => description;
        public List<UndoAction> Actions => actions;
        public Guid Id => actions[^1].Id;
    }

    private sealed record BatchAction(Func<Task> UndoFunc, Func<Task>? RedoFunc, UndoReplayGroup? ReplayGroup);

#pragma warning disable S3871 // The exception never leaves the service. It marks a stale persisted entry internally.
    private sealed class UndoConflictException : Exception;
#pragma warning restore S3871

    public void Dispose()
    {
        if (_session is not null && _sessionSubscribed)
        {
            _session.Changed -= OnSessionChanged;
        }

        _undoLock.Dispose();
    }

    private sealed class UndoBatch : IDisposable
    {
        private readonly UndoService _service;

        public UndoBatch(UndoService service, string description)
        {
            _service = service;
            _service.StartBatch(description);
        }

        public void Dispose() => _service.EndBatch();
    }
}
