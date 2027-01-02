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

public partial class MainBoard
{
    private bool _boardClientScriptsStarted;
    private bool _shortcutsEnabled = true;
    private DotNetObjectReference<MainBoard>? _selfRef;
    private ElementReference _swipeAreaRef;
    private ElementReference _sectionTab0Ref;
    private ElementReference _sectionTab1Ref;
    private ElementReference _sectionTab2Ref;
    private bool? _isMobileViewport;
    private bool? _isPhoneViewport;
    private bool _swipeInitialized;
    private bool _onboardingDismissed;
    private bool _onboardingChecked;
    private string? _lastComposeQueryUri;

    private bool ShowOnboarding =>
        _initialLoadComplete && _loadError is null && !HasBoardItems() && _onboardingChecked && !_onboardingDismissed;

    private void OnPreferencesChanged(object? sender, EventArgs e)
    {
        _ = InvokeAsync(async () =>
        {
            await LoadShortcutsPreferenceAsync();
            StateHasChanged();
        });
    }

    private async Task LoadShortcutsPreferenceAsync()
    {
        try
        {
            var prefs = await PreferencesService.GetFastAsync();
            _shortcutsEnabled = prefs.EnableKeyboardShortcuts;
        }
        catch
        {
            // Ignore the error if settings storage fails.
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            // Preload SortableJS and the board reordering scripts during the initial data load.
            _ = PreloadSortableScriptsAsync();
            _ = LoadOnboardingDismissedAsync();
        }

        if (_initialLoadComplete && _loadError is null)
        {
            await TryHandleQuickAddAsync();
            await TryHandleComposeQueryAsync();
        }

        if (_initialLoadComplete && _loadError is null && !_boardClientScriptsStarted)
        {
            await StartBoardClientScriptsAsync();
        }

        if (_boardClientScriptsStarted)
        {
            await EnsureSwipeAsync();
        }
    }

    private string OnboardingStorageKey()
    {
        var email = ClientSession.Email?.Trim().ToLowerInvariant();
        return string.IsNullOrWhiteSpace(email)
            ? "habitinator-onboarding-dismissed:guest"
            : $"habitinator-onboarding-dismissed:{email}";
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "String JS interop return value is primitive and trim-safe.")]
    private async Task LoadOnboardingDismissedAsync()
    {
        try
        {
            var key = OnboardingStorageKey();
            var value = JS is IJSInProcessRuntime sync
                ? sync.Invoke<string?>("localStorage.getItem", key)
                : await JS.InvokeAsync<string?>("localStorage.getItem", key);
            _onboardingDismissed = string.Equals(value, "1", StringComparison.Ordinal);
        }
        catch
        {
            _onboardingDismissed = false;
        }
        finally
        {
            _onboardingChecked = true;
            if (!HasBoardItems())
            {
                await InvokeAsync(StateHasChanged);
            }
        }
    }

    private async Task OnboardingDismissAsync()
    {
        _onboardingDismissed = true;
        try
        {
            await JS.InvokeVoidAsync("localStorage.setItem", OnboardingStorageKey(), "1");
        }
        catch
        {
            // Best effort. The board still hides the chooser once items exist.
        }

        StateHasChanged();
    }

    private async Task OnboardingStartFromGoalAsync()
    {
        var aiEnabled = false;
        try
        {
            var prefs = await PreferencesService.GetAsync();
            aiEnabled = prefs.Ai.Enabled;
        }
        catch
        {
            aiEnabled = false;
        }

        if (!aiEnabled)
        {
            UiSessionState.PendingAiPrompt = null;
            UiSessionState.AutoSendPendingAiPrompt = true;
            UiSessionState.SetAiDrawer(true);
            await Notifier.NotifyAsync(
                Loc.Board["Turn on the AI assistant in Settings to start from a goal."],
                Severity.Info);
            return;
        }

        UiSessionState.AutoSendPendingAiPrompt = false;
        UiSessionState.PendingAiPrompt = Loc.Ai["Help me turn my goal into habits, dailies, and todos. My goal is: "];
        UiSessionState.SetAiDrawer(true);
    }

    private async Task OnboardingUseTemplateAsync(string templateKey)
    {
        var template = BoardStarterTemplates.Find(templateKey);
        if (template is null)
        {
            return;
        }

        try
        {
            using var batch = UndoService.BeginBatch(Loc.Board["Added {0} template", template.Name]);
            await SeedTemplateItemsAsync(template.Items);
            await OnBoardChanged();
            await Notifier.NotifyAsync(Loc.Board["Added the {0} starter board.", template.Name], MudBlazor.Severity.Success);
        }
        catch
        {
            await Notifier.NotifyAsync(Loc.Board["Couldn't add the starter board. Try again."], MudBlazor.Severity.Error);
        }
    }

    private async Task SeedTemplateItemsAsync(IEnumerable<BoardStarterItem> items)
    {
        foreach (var spec in items)
        {
            var created = await BoardDataService.CreateItemAsync(spec.Section, spec.Title);
            if (spec.Tags is null && spec.Section != BoardSection.Habit)
            {
                continue;
            }

            if (created is HabitItem habit)
            {
                await BoardDataService.UpdateHabitAsync(created.Id, UpdateHabitArgs.From(habit) with
                {
                    Tags = spec.Tags ?? created.Tags,
                    ResetPeriod = spec.ResetPeriod ?? habit.ResetPeriod,
                    TargetCount = spec.TargetCount
                });
            }
            else if (created is DailyItem daily)
            {
                await BoardDataService.UpdateDailyAsync(created.Id, UpdateDailyArgs.From(daily) with { Tags = spec.Tags });
            }
            else if (created is TodoItem todo)
            {
                await BoardDataService.UpdateTodoAsync(created.Id, UpdateTodoArgs.From(todo) with { Tags = spec.Tags });
            }
        }
    }

    /// <summary>
    ///     Handles a quick-add request from a platform entry point, such as the home-screen
    ///     widget. The request opens the item straight in the editor, the same way the PWA
    ///     shortcut does.
    /// </summary>
    private async Task TryHandleQuickAddAsync()
    {
        if (QuickAddRequests.TryTake(out var section))
        {
            await CreateItemPublicAsync(section);
        }
    }

    /// <summary>A request can arrive while the board is already open, for example from the widget.</summary>
    private void OnQuickAddRequested(object? sender, EventArgs e)
    {
        _ = InvokeAsync(async () =>
        {
            if (_initialLoadComplete && _loadError is null)
            {
                await TryHandleQuickAddAsync();
            }
        });
    }

    /// <summary>
    ///     Handles the PWA "New to-do" shortcut. The item opens straight in the editor so the
    ///     shortcut lands on the task, not on a board the user still has to scan.
    /// </summary>
    private async Task TryHandleComposeQueryAsync()
    {
        var uri = Nav.Uri;
        if (string.Equals(uri, _lastComposeQueryUri, StringComparison.Ordinal)
            || !TryGetQueryValue(uri, "compose", out var value)
            || !string.Equals(value, "todo", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _lastComposeQueryUri = uri;
        try
        {
            await CreateItemPublicAsync(BoardSection.Todo);
        }
        finally
        {
            // Remove the shortcut query only after the editor closes. Navigating
            // while the dialog is open can tear down its provider and leave the
            // create task waiting on a result that never arrives.
            Nav.NavigateTo(Nav.GetUriWithQueryParameter("compose", (string?)null), replace: true);
        }
    }

    private static bool TryGetQueryValue(string uri, string key, out string? value)
    {
        value = null;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed))
        {
            return false;
        }

        foreach (var part in parsed.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = part.IndexOf('=');
            var name = separator < 0 ? part : part[..separator];
            if (!string.Equals(Uri.UnescapeDataString(name), key, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            value = separator < 0
                ? string.Empty
                : Uri.UnescapeDataString(part[(separator + 1)..].Replace("+", " ", StringComparison.Ordinal));
            return true;
        }

        return false;
    }

    private async Task OnboardingLoadDemoAsync()
    {
        if (ClientSession.IsLocalOnly)
        {
            try
            {
                using var batch = UndoService.BeginBatch(Loc.Board["Loaded demo board"]);
                foreach (var template in BoardStarterTemplates.All)
                {
                    await SeedTemplateItemsAsync(template.Items);
                }

                await OnBoardChanged();
                await Notifier.NotifyAsync(Loc.Board["Demo board loaded."], MudBlazor.Severity.Success);
            }
            catch
            {
                await Notifier.NotifyAsync(Loc.Board["Couldn't load demo. Try again."], MudBlazor.Severity.Error);
            }

            return;
        }

        try
        {
            var http = HttpFactory.CreateClient("api");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var response = await http.PostAsync("api/board/seed-demo", null, cts.Token);
            response.EnsureSuccessStatusCode();
        }
        catch
        {
            await Notifier.NotifyAsync(Loc.Board["Couldn't load demo. Try again."], MudBlazor.Severity.Error);
            return;
        }

        // Pull the newly seeded demo rows into the local mirror before reloading the board
        // instead of reading the empty mirror and suppressing the SignalR refresh.
        try
        {
            using var syncCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await BoardSyncRequestor.SyncNowAsync(syncCts.Token);
        }
        catch
        {
            // Periodic sync or SignalR refresh will still hydrate the seeded rows.
        }

        await LoadBoardAsync(usePrerenderedState: false);
    }

    private async Task PreloadSortableScriptsAsync()
    {
        await Task.WhenAll(
            ScriptLoaderJs.SafeLoadAsync(JS, ScriptLoaderJs.SortableMin),
            ScriptLoaderJs.SafeLoadAsync(JS, ScriptLoaderJs.BoardSortable));
    }

    private async Task StartBoardClientScriptsAsync()
    {
        _boardClientScriptsStarted = true;

        // The retro prompt reads local state only, so it starts before the board
        // scripts load. A script fetch or viewport setup delay then cannot hold
        // up the prompt.
        _dailyRetroClientReady = true;
        _ = InvokeAsync(TryOpenDailyYesterdayRetroIfNeededAsync);
        // The server prerender snapshot already carries freshly calculated streaks.
        if (!_loadedFromPrerender)
        {
            _ = RefreshStreaksAsync();
        }

        try
        {
            _selfRef = DotNetObjectReference.Create(this);
            await Task.WhenAll(
                ScriptLoaderJs.LoadAsync(JS, ScriptLoaderJs.CommandPalette),
                ScriptLoaderJs.LoadAsync(JS, ScriptLoaderJs.BoardViewport));
            await KeyboardShortcutsJs.StartAsync(JS, _selfRef);

            var previousMobile = _isMobileViewport;
            if (_isMobileViewport is null || _isPhoneViewport is null)
            {
                try
                {
                    _isMobileViewport = await BoardViewportJs.IsMobileAsync(JS);
                    _isPhoneViewport = await BoardViewportJs.IsPhoneAsync(JS);
                    UiSessionState.IsMobileViewport = _isMobileViewport;
                    UiSessionState.IsPhoneViewport = _isPhoneViewport;
                }
                catch (Exception ex) when (JsInvokeSafe.IsBenignJsFailure(ex))
                {
                    // Leave the viewport unknown. The board renders both branches and CSS
                    // picks one, so a failed probe cannot leave a phone with an empty board.
                    _isMobileViewport = null;
                    _isPhoneViewport = null;
                }
            }
            await BoardViewportJs.WatchAsync(JS, _selfRef);
            if (_isMobileViewport is not null && _isMobileViewport != previousMobile)
            {
                // The pre-interactive render used both branches. Collapse to the one
                // that matches the viewport once the script answers.
                await InvokeAsync(StateHasChanged);
            }
        }
        catch (Exception ex) when (ex is JSDisconnectedException or OperationCanceledException or InvalidOperationException)
        {
            // Ignored during page navigation
        }
        catch (JSException)
        {
            _boardClientScriptsStarted = false;
        }
    }


    /// <summary>
    ///     Called by <c>HabitinatorBoardViewport</c> when the viewport crosses the mobile breakpoint.
    ///     Only one column branch stays mounted, so a switch mounts the other branch and moves
    ///     swipe handling with it.
    /// </summary>
    [JSInvokable]
    public async Task OnViewportChanged(bool isMobile)
    {
        if (_isMobileViewport == isMobile)
        {
            return;
        }

        _isMobileViewport = isMobile;
        UiSessionState.IsMobileViewport = isMobile;
        await InvokeAsync(StateHasChanged);
    }

    /// <summary>
    ///     <c>HabitinatorBoardViewport</c> calls this when the viewport crosses the phone breakpoint.
    ///     On phones the search row becomes a bottom thumb bar. The tags menu opens upward.
    /// </summary>
    [JSInvokable]
    public async Task OnPhoneViewportChanged(bool isPhone)
    {
        if (_isPhoneViewport == isPhone)
        {
            return;
        }

        _isPhoneViewport = isPhone;
        UiSessionState.IsPhoneViewport = isPhone;
        await InvokeAsync(StateHasChanged);
    }

    /// <summary>
    ///     Swipe gestures work in the mobile branch only. The swipe area ref exists only while
    ///     that branch is mounted. This method starts swipe handling from the ref and tears it
    ///     down when the branch unmounts.
    /// </summary>
    private async Task EnsureSwipeAsync()
    {
        if (_isMobileViewport is true && !_swipeInitialized && _swipeAreaRef.Context is not null)
        {
            _selfRef ??= DotNetObjectReference.Create(this);
            _swipeInitialized = await BoardSwipeJs.TryInitAsync(JS, _swipeAreaRef, _selfRef);
        }
        else if (_isMobileViewport is not true && _swipeInitialized)
        {
            await BoardSwipeJs.SafeDestroyAsync(JS, _swipeAreaRef);
            _swipeInitialized = false;
        }
    }
}
