#pragma warning disable S4487, S2325, S3459, S8949, S6966 // Razor markup reads and assigns the flagged fields through @if bindings and @ref. The flagged methods call injected services and ComponentBase members. Sonar analyzes this code-behind file in isolation.
using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Js;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

using MudBlazor;

namespace App.Shared.RCL.Components;

public partial class MainBoard : IAsyncDisposable
{
    private IReadOnlyList<HabitItem> Habits { get; set; } = [];
    private IReadOnlyList<DailyItem> Dailies { get; set; } = [];
    private IReadOnlyList<TodoItem> Todos { get; set; } = [];
    private bool _isLoading;
    private bool _initialLoadComplete;
    private bool _loadedFromPrerender;
    private int _boardLoadVersion;
    private int _boardListsVersion;
    private Task _initialDataReady = Task.CompletedTask;
    private HashSet<Guid> _pendingItemIds = [];
    private string? _loadError;
    private PersistingComponentStateSubscription _subscription;

    protected override async Task OnInitializedAsync()
    {
        _subscription = ApplicationState.RegisterOnPersisting(PersistBoardData);
        _searchText = UiSessionState.SearchText;
        _selectedFilterTags.Clear();
        foreach (var tag in UiSessionState.SelectedFilterTags)
        {
            _selectedFilterTags.Add(tag);
        }
        _requireAllFilterTags = UiSessionState.RequireAllFilterTags;
        _quickFilter = UiSessionState.QuickFilter;
        _mobileSectionIndex = UiSessionState.MobileSectionIndex;
        InitializeViewportFromSessionOrJs();

        if (TakeRestoredSnapshot() is { } restored
            && IsNonEmptySnapshot(restored))
        {
            // The snapshot came from the server prerender. The local mirror may
            // hold changes that the server snapshot does not, so the board reads
            // it after the first paint.
            _loadedFromPrerender = true;
            ApplySnapshot(restored);
        }
        else if (BoardDataService.TryGetCachedSnapshot(out var cached)
            && cached is not null
            && IsNonEmptySnapshot(cached))
        {
            ApplySnapshot(cached);
        }
        else if (IsServerPrerender)
        {
            // The server has the user's rows right now. Rendering them into the
            // prerendered HTML means the board is on screen at first paint
            // instead of after the WebAssembly runtime boots and reads the
            // IndexedDB mirror. The snapshot is persisted, so the interactive
            // render reuses it without another database read.
            await SafeInitializeAsync(() => UserDay.InitializeAsync());
            if (await TryLoadPrerenderSnapshotAsync() is { } prerendered)
            {
                _loadedFromPrerender = true;
                ApplySnapshot(prerendered);
            }
        }

        if (!_initialLoadComplete)
        {
            // No usable rows yet. Show skeletons on first paint while the local
            // mirror loads in the background. Empty snapshots keep the loading
            // state. The board never flashes empty before the remote hydrate.
            _isLoading = true;
        }

        BoardSync.Changed += OnBoardSyncStatusChanged;
        UserDay.DayChanged += OnUserDayChanged;
        QuickAddRequests.Requested += OnQuickAddRequested;
        RemoteBoardRefresh.RegisterForRemoteRefresh(HandleRemoteBoardRefreshedAsync);
        UndoService.OnUndoPerformed += HandleHistoryPerformed;
        UndoService.OnRedoPerformed += HandleHistoryPerformed;
        PreferencesService.Changed += OnPreferencesChanged;

        if (IsServerPrerender)
        {
            // Prerender only. The interactive render restores the persisted
            // snapshot in the branch above.
            return;
        }

        // Preferences, the date format, and the local mirror load together off
        // the render path. The first paint shows cached rows or skeletons. The
        // retro prompt awaits this task instead of a network pull.
        _initialDataReady = InitializeBoardAsync();
    }

    /// <summary>
    ///     True while the page is rendered on the server for the first response.
    ///     The WebAssembly client and Blazor Hybrid both run an in-process JS
    ///     runtime, so the check excludes them even if their renderer reports a
    ///     non-interactive state during startup.
    /// </summary>
    private bool IsServerPrerender =>
        !RendererInfo.IsInteractive && JS is not IJSInProcessRuntime;

    private void ApplySnapshot(BoardSnapshot snapshot)
    {
        Habits = snapshot.Habits;
        Dailies = snapshot.Dailies;
        Todos = snapshot.Todos;
        MarkBoardListsChanged();
        PruneStaleFilterTags();
        RecomputeFilters();
        _initialLoadComplete = true;
        _isLoading = false;
        InitialBoardLoad.MarkComplete();
    }

    /// <summary>
    ///     Bumps the version the timer panel watches. Comparing the lists themselves would
    ///     rebuild the target options after every snapshot patch, which runs on each tap.
    /// </summary>
    private void MarkBoardListsChanged() => _boardListsVersion++;

    /// <summary>
    ///     Loads the board on the server during prerender. If the load fails, the
    ///     method returns null and the server renders the skeleton. The client
    ///     then loads the board interactively.
    /// </summary>
    private async Task<BoardSnapshot?> TryLoadPrerenderSnapshotAsync()
    {
        // The service worker stores this response for offline reloads. A board
        // frozen into that shell would hide every later local change, so the
        // offline shell keeps the skeleton and the client reads the local mirror.
        if (Nav.Uri.Contains("offlineShell=", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            // The client reads the local mirror right after hydration. A slow server
            // must not hold the first response for ten seconds for rows the device
            // may already have.
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            return await BoardDataService.GetSnapshotAsync(cts.Token);
        }
        catch
        {
            return null;
        }
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Boolean JS interop return value is primitive and trim-safe.")]
    private void InitializeViewportFromSessionOrJs()
    {
        if (UiSessionState.IsMobileViewport is not null)
        {
            _isMobileViewport = UiSessionState.IsMobileViewport;
            _isPhoneViewport = UiSessionState.IsPhoneViewport;
            return;
        }

        if (JS is not IJSInProcessRuntime sync)
        {
            return;
        }

        try
        {
            _isMobileViewport = sync.Invoke<bool>("habitinatorViewport.isMobile");
            _isPhoneViewport = sync.Invoke<bool>("habitinatorViewport.isPhone");
            UiSessionState.IsMobileViewport = _isMobileViewport;
            UiSessionState.IsPhoneViewport = _isPhoneViewport;
        }
        catch
        {
            // Keep null when the inline helper is missing, as in MAUI or unit tests.
        }
    }

    private async Task InitializeBoardAsync()
    {
        // Start preferences, date format, and the local board read together so the
        // first paint shows cached or IndexedDB rows without serializing behind settings.
        var dayInitTask = SafeInitializeAsync(() => UserDay.InitializeAsync());
        var prefsTask = Task.WhenAll(
            SafeInitializeAsync(() => DateFormatService.InitializeAsync()),
            SafeInitializeAsync(LoadShortcutsPreferenceAsync));

        var wasAlreadyLoaded = _initialLoadComplete;
        if (!_initialLoadComplete)
        {
            try
            {
                await LoadInitialBoardAsync();
            }
            catch
            {
                // LoadAsync records _loadError for the retry UI. Anything escaping
                // here, like a disposed scope or a snackbar failure, must not stall init.
            }

            // Paint the loaded local mirror immediately instead of holding skeletons
            // behind day and preference initialization.
            try
            {
                await InvokeAsync(StateHasChanged);
            }
            catch
            {
                return;
            }
        }

        await dayInitTask;
        try
        {
            await prefsTask;
        }
        catch
        {
            // Best effort. Board renders with defaults.
        }

        // LoadInitialBoardAsync already refreshed pending markers via LoadBoardAsync.
        // When starting from a cached or prerendered snapshot, read pending outbox entries
        // once. Overlay the local mirror onto a fresh server prerender only when unsent
        // local writes exist. Otherwise a stale mirror from an earlier day could replace
        // fresh server rows or make yesterday's dailies look missed.
        var changed = false;
        if (wasAlreadyLoaded && await RefreshPendingMarkersAsync())
        {
            changed = true;
        }

        if (_loadedFromPrerender && _pendingItemIds.Count > 0 && await ApplyLocalMirrorAsync())
        {
            changed = true;
        }

        // Preferences carry the day start. Re-normalize the rows already on screen and
        // recompute the due counts so the board and the retro prompt agree on
        // the current day, even when the prerendered snapshot is from just
        // before a rollover.
        if (ApplyLocalDayToBoardLists())
        {
            changed = true;
        }

        if (!changed)
        {
            return;
        }

        try
        {
            await InvokeAsync(StateHasChanged);
        }
        catch
        {
            // The board was disposed before background init finished.
        }
    }

    private static bool IsNonEmptySnapshot(BoardSnapshot snapshot) =>
        snapshot.Habits.Count + snapshot.Dailies.Count + snapshot.Todos.Count > 0;

    private async Task<bool> ApplyLocalMirrorAsync()
    {
        var version = Volatile.Read(ref _boardLoadVersion);
        try
        {
            var snapshot = await BoardDataService.GetSnapshotAsync();
            if (!IsNonEmptySnapshot(snapshot))
            {
                return false;
            }

            // A sync or a mutation painted newer rows while the mirror loaded.
            if (Volatile.Read(ref _boardLoadVersion) != version)
            {
                return false;
            }

            if (Habits.SequenceEqual(snapshot.Habits)
                && Dailies.SequenceEqual(snapshot.Dailies)
                && Todos.SequenceEqual(snapshot.Todos))
            {
                return false;
            }

            Habits = snapshot.Habits;
            Dailies = snapshot.Dailies;
            Todos = snapshot.Todos;
            MarkBoardListsChanged();
            return true;
        }
        catch
        {
            // Keep the prerendered rows. The sync loop retries the local read.
            return false;
        }
    }

    /// <summary>
    ///     Applies the current local day to rows that may have been restored from
    ///     prerender or a cache built before the day boundary.
    /// </summary>
    private bool ApplyLocalDayToBoardLists()
    {
        var today = UserDay.Today;
        var nextHabits = Habits.Select(h => BoardItemMapper.WithLocalDay(h, today)).ToList();
        var nextDailies = Dailies.Select(d => BoardItemMapper.WithLocalDay(d, today)).ToList();
        var nextTodos = Todos.Select(t => BoardItemMapper.WithLocalDay(t, today)).ToList();
        var changed = !Habits.SequenceEqual(nextHabits)
            || !Dailies.SequenceEqual(nextDailies)
            || !Todos.SequenceEqual(nextTodos);
        if (!changed)
        {
            return false;
        }

        Habits = nextHabits;
        Dailies = nextDailies;
        Todos = nextTodos;
        MarkBoardListsChanged();
        RecomputeFilters();
        ApplyDefaultMobileSection();
        return true;
    }

    private bool HasBoardItems() =>
        Habits.Count + Dailies.Count + Todos.Count > 0;

    private async Task LoadInitialBoardAsync()
    {
        if (_initialLoadComplete)
        {
            return;
        }

        try
        {
            // Read the local mirror first without waiting on session auth.
            // LocalFirstBoardDataService falls back to the stored BoundUserKey.
            await LoadAsync(() => LoadBoardAsync());
            if (_loadError is not null)
            {
                _initialLoadComplete = true;
                InitialBoardLoad.MarkComplete();
                return;
            }

            if (HasBoardItems())
            {
                _initialLoadComplete = true;
                InitialBoardLoad.MarkComplete();
                return;
            }

            // Local mirror is empty. Wait briefly for auth state before pulling remote rows
            // so a returning user never sees an empty board flash before the initial hydrate.
            var wasLoggedIn = ClientSession.IsLoggedIn;
            await EnsureAuthReadyAsync();
            if (!wasLoggedIn && ClientSession.IsLoggedIn)
            {
                await LoadAsync(() => LoadBoardAsync());
                if (_loadError is not null || HasBoardItems())
                {
                    _initialLoadComplete = true;
                    InitialBoardLoad.MarkComplete();
                    return;
                }
            }

            // Empty local mirror. Pull once while skeletons stay up. A returning
            // user never sees an empty board flash before remote rows arrive.
            // Data saver is on for the paused case. Sync now fills the mirror.
            try
            {
                if (!BoardSync.IsPaused)
                {
                    // A cold demo seed can take a few seconds. Keep the skeletons up long
                    // enough for the first rows, but do not hold an empty board for the HTTP
                    // timeout when the server is unreachable. The sync loop retries later.
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await BoardSyncRequestor.SyncNowAsync(cts.Token);
                    await LoadBoardAsync();
                }
            }
            catch
            {
                // Offline or remote failed. The empty state below is real.
            }

            _initialLoadComplete = true;
            InitialBoardLoad.MarkComplete();
        }
        catch
        {
            _initialLoadComplete = true;
            InitialBoardLoad.MarkComplete();
        }
    }

    private async Task EnsureAuthReadyAsync()
    {
        // MainBoard mounts only inside an authorized view. On MAUI a logged-in
        // gate guards it instead. A false IsLoggedIn here means the session
        // provider has not caught up yet. The user is not anonymous.
        // The local read is keyed by user. A brief wait avoids an empty
        // snapshot and the empty-board flash.
        if (ClientSession.IsLoggedIn)
        {
            return;
        }

        try
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnChanged(object? sender, EventArgs e) => tcs.TrySetResult();
            ClientSession.Changed += OnChanged;
            try
            {
                if (ClientSession.IsLoggedIn)
                {
                    return;
                }

                await tcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
            }
            finally
            {
                ClientSession.Changed -= OnChanged;
            }
        }
        catch
        {
            // The wait timed out or failed. The load below still runs.
        }
    }

    private static async Task SafeInitializeAsync(Func<Task> init)
    {
        try
        {
            await init();
        }
        catch
        {
            // Best effort. Callers fall back to defaults.
        }
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "PersistentComponentState 11.0 exposes only the JSON overloads. BoardSnapshot is rooted in TrimmerRoots.xml.")]
    private BoardSnapshot? TakeRestoredSnapshot()
        => ApplicationState.TryTakeFromJson<BoardSnapshot>("board_snapshot", out var restored) ? restored : null;

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "PersistentComponentState 11.0 exposes only the JSON overloads. BoardSnapshot is rooted in TrimmerRoots.xml.")]
    private void PersistBoardSnapshot(BoardSnapshot snapshot)
        => ApplicationState.PersistAsJson("board_snapshot", snapshot);

    private Task PersistBoardData()
    {
        // Prerender registers this before the local mirror loads. An
        // unconditional persist would cache an empty board and flash it on
        // the next start. Persist only usable rows.
        if (!_initialLoadComplete || _loadError is not null || !HasBoardItems())
        {
            return Task.CompletedTask;
        }

        var snapshot = new BoardSnapshot(
            Habits,
            Dailies,
            Todos
        );
        PersistBoardSnapshot(snapshot);
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            _searchDebounceCts?.Cancel();
        }
        catch
        {
            // Best effort during disposal.
        }
        _searchDebounceCts?.Dispose();
        _searchDebounceCts = null;
        BoardSync.Changed -= OnBoardSyncStatusChanged;
        UserDay.DayChanged -= OnUserDayChanged;
        QuickAddRequests.Requested -= OnQuickAddRequested;
        RemoteBoardRefresh.UnregisterForRemoteRefresh(HandleRemoteBoardRefreshedAsync);
        UndoService.OnUndoPerformed -= HandleHistoryPerformed;
        UndoService.OnRedoPerformed -= HandleHistoryPerformed;
        PreferencesService.Changed -= OnPreferencesChanged;
        if (_boardClientScriptsStarted)
        {
            if (_swipeInitialized)
            {
                await BoardSwipeJs.SafeDestroyAsync(JS, _swipeAreaRef);
                _swipeInitialized = false;
            }
            await BoardViewportJs.SafeUnwatchAsync(JS);
            await KeyboardShortcutsJs.SafeStopAsync(JS);
        }

        _selfRef?.Dispose();
        _selfRef = null;
        _subscription.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task OnBoardChanged()
    {
        _lastLocalMutationTime = DateTimeOffset.UtcNow;
        await LoadBoardAsync();
    }

    private async Task RetryLoadAsync()
    {
        await LoadAsync(() => LoadBoardAsync());
        if (_loadError is null && _dailyRetroClientReady)
        {
            await TryOpenDailyYesterdayRetroIfNeededAsync();
        }
    }

    private async Task LoadAsync(Func<Task> load)
    {
        _isLoading = true;
        _loadError = null;
        try
        {
            await load();
        }
        catch (Exception ex)
        {
            _loadError = ex is InvalidOperationException
                ? ex.Message
                : Loc.Board["Couldn't load board. Try again."];
            await Notifier.NotifyAsync(_loadError, MudBlazor.Severity.Error);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private async Task LoadBoardAsync(bool usePrerenderedState = true)
    {
        Interlocked.Increment(ref _boardLoadVersion);
        if (usePrerenderedState
            && TakeRestoredSnapshot() is { } restored)
        {
            Habits = restored.Habits;
            Dailies = restored.Dailies;
            Todos = restored.Todos;
        }
        else
        {
            var snapshot = await BoardDataService.GetSnapshotAsync();
            Habits = snapshot.Habits;
            Dailies = snapshot.Dailies;
            Todos = snapshot.Todos;
        }
        MarkBoardListsChanged();
        PruneStaleFilterTags();
        RecomputeFilters();
        PruneSelection();
        ApplyDefaultMobileSection();
        await RefreshPendingMarkersAsync();
    }

    /// <summary>Rebuilds the set of cards whose outbox operation has not drained yet.</summary>
    private async Task<bool> RefreshPendingMarkersAsync()
    {
        try
        {
            var pending = await BoardDataService.GetPendingOutboxAsync();
            var next = BoardOutboxReferencedIds.CollectFromPayloads(
                pending.Select(p => (p.Kind, p.PayloadJson)));
            if (_pendingItemIds.SetEquals(next))
            {
                return false;
            }

            _pendingItemIds = next;
            return true;
        }
        catch
        {
            // Keep the last known markers. A failed read must not clear warnings.
            return false;
        }
    }
}
