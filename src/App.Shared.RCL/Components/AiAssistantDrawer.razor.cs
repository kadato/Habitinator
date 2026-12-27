#pragma warning disable S8949, CA1859 // Partial component: fire-and-forget interop tasks and collection fields read by the Razor markup.
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Js;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

using MudBlazor;

namespace App.Shared.RCL.Components;

public partial class AiAssistantDrawer
{
    [Inject]
    private IServiceProvider Services { get; set; } = default!;

    private ILogger<AiAssistantDrawer>? Logger =>
        Services?.GetService<ILogger<AiAssistantDrawer>>();

    private readonly List<AiChatQuickPrompt> _quickPrompts =
    [
        new(Loc.Ai["Plan my day"], "Plan my day based on today dailies and active todos", Icons.Material.Filled.WbSunny),
        new(Loc.Ai["What is pending?"], "What dailies and todos do I have left for today?", Icons.Material.Filled.Checklist),
        new(Loc.Ai["Suggest habits"], "Suggest 3 positive daily habits for better focus and health", Icons.Material.Filled.Lightbulb),
        new(Loc.Ai["Focus stats"], "Show my timer summary and focus minutes", Icons.Material.Filled.Timer),
    ];

    private readonly List<AiChatMention> _mentionItems = [];
    private BoardSnapshot? _boardSnapshot;
    private string _inputText = string.Empty;
    private string _announcement = string.Empty;
    private string? _activeModel;
    private bool _isSending;
    private bool _isStreaming;
    private bool _confirmingArchive;
    private CancellationTokenSource? _streamCts;
    private readonly CancellationTokenSource _disposeCts = new();
    private UserPreferences? _preferences;
    private IReadOnlyList<AiModelOption> _modelOptions = [];

    /// <summary>
    ///     Tokens arrive far faster than a screen can show them. One render per token re-parses
    ///     the thread and hits JS for the scroll on every chunk, so batch the deltas into one
    ///     render per interval.
    /// </summary>
    private const int StreamRenderIntervalMs = 80;
    private int _streamRenderScheduled;

    /// <summary>On phones, the drawer opens as a bottom sheet. On wider screens, the drawer docks on the side.</summary>
    private bool _isPhoneSheet;

    private bool _sheetScriptsStarted;
    private bool _headerChromeInitialized;
    private bool _threadsLoaded;

    /// <summary>
    ///     The drawer content mounts on first open. Most sessions never open it, and the
    ///     header, message list, and composer are a large slice of the page DOM.
    /// </summary>
    private bool _contentMounted;
    private DotNetObjectReference<AiAssistantDrawer>? _sheetRef;
    private ElementReference _sheetHeaderRef;
    private AiAssistantHeader? _headerComponent;

    /// <summary>Per-user storage key. A shared browser must not show one account's chats to another.</summary>
    private string _threadsStorageKey = AiChatStorage.StorageKey(null);

    private AiChatThreadStore? _threadStore;

    private AiChatThreadStore ThreadStore => _threadStore ??= new AiChatThreadStore(JS);

    private bool AiEnabled => _preferences?.Ai.Enabled == true;

    private Anchor DrawerAnchor => _isPhoneSheet ? Anchor.Bottom : Anchor.Right;

    protected override async Task OnInitializedAsync()
    {
        _contentMounted = UiSessionState.IsAiDrawerOpen;
        InitializePhoneSheetFromJs();
        UiSessionState.OnAiDrawerChanged += HandleDrawerChanged;
        Session.Changed += OnSessionChanged;
        _threadsStorageKey = AiChatStorage.StorageKey(Session.Email);
        if (_contentMounted)
        {
            try
            {
                await UserDay.InitializeAsync();
                await LoadPreferencesAsync();
                await LoadThreadsAsync();
            }
            catch
            {
                // Best-effort initial hydration. Opening or refreshing retries.
            }
        }
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Boolean JS interop return value is primitive and trim-safe.")]
    private void InitializePhoneSheetFromJs()
    {
        if (JS is not IJSInProcessRuntime sync)
        {
            return;
        }

        try
        {
            _isPhoneSheet = sync.Invoke<bool>("habitinatorViewport.isPhone");
        }
        catch
        {
            // Keep the default when the inline helper is missing, as in MAUI or unit tests.
        }
    }

    /// <summary>
    ///     Reads the stored chat threads on first open. The drawer is mounted in the layout on
    ///     every page, so loading history at boot did work for every visitor who never opens it.
    /// </summary>
    /// <returns>True when stored history replaced the boot greeting and the caller must repaint.</returns>
    private async Task<bool> LoadThreadsAsync()
    {
        if (_threadsLoaded)
        {
            return false;
        }

        ThreadStore.EnsureThread(_activeModel);
        var replacedGreeting = await ThreadStore.RestoreAfterBootAsync(_threadsStorageKey);
        // Restored stays false when storage throws, which can happen during prerender.
        // The next render retries.
        _threadsLoaded = ThreadStore.Restored;
        return replacedGreeting;
    }

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        var key = AiChatStorage.StorageKey(Session.Email);
        if (string.Equals(key, _threadsStorageKey, StringComparison.Ordinal))
        {
            return;
        }

        _threadsStorageKey = key;
        ThreadStore.Reset();
        _threadsLoaded = false;
        if (!_contentMounted)
        {
            return;
        }

        _ = InvokeAsync(async () =>
        {
            await LoadThreadsAsync();
            StateHasChanged();
        });
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_contentMounted && !_sheetScriptsStarted)
        {
            _sheetScriptsStarted = true;
            await StartSheetScriptsAsync();
        }

        if (_contentMounted && _headerComponent is not null && !_headerChromeInitialized)
        {
            await InitHeaderChromeAsync();
        }

        if (_contentMounted && !ThreadStore.Restored && await LoadThreadsAsync())
        {
            // The interactive runtime replaced the prerender greeting with stored threads.
            StateHasChanged();
        }
    }

    /// <summary>
    /// On phones, this drawer opens as a bottom sheet. The drawer reads the
    /// viewport once before the first open, so the first open uses the right
    /// anchor. The drawer then tracks rotation. The header supports swipe down to close.
    /// </summary>
    private async Task StartSheetScriptsAsync()
    {
        try
        {
            await Task.WhenAll(
                ScriptLoaderJs.LoadAsync(JS, ScriptLoaderJs.BoardViewport),
                ScriptLoaderJs.LoadAsync(JS, ScriptLoaderJs.ModalSwipe),
                ScriptLoaderJs.LoadAsync(JS, ScriptLoaderJs.AiChat));
            try
            {
                _isPhoneSheet = await BoardViewportJs.IsPhoneAsync(JS);
            }
            catch (Exception ex) when (JsInvokeSafe.IsBenignJsFailure(ex))
            {
                _isPhoneSheet = false;
            }
            _sheetRef = DotNetObjectReference.Create(this);
            await BoardViewportJs.WatchPhoneSheetAsync(JS, _sheetRef);
            await AiChatJs.SetJumpLabelsAsync(JS, Loc.Ai["↓ Latest"], Loc.Ai["Jump to latest message"]);
            if (_isPhoneSheet)
            {
                await InvokeAsync(StateHasChanged);
            }
        }
        catch (Exception ex) when (ex is JSDisconnectedException or OperationCanceledException or InvalidOperationException)
        {
            // Ignored during page navigation
        }
        catch (JSException)
        {
            _sheetScriptsStarted = false;
        }
    }

    /// <summary>
    ///     Runs once, after the drawer content first mounts. The header exists only after that,
    ///     so the swipe handle and the scroll-area listener also start then.
    /// </summary>
    private async Task InitHeaderChromeAsync()
    {
        if (_headerComponent is null || _sheetRef is null)
        {
            return;
        }

        _headerChromeInitialized = true;
        try
        {
            _sheetHeaderRef = _headerComponent.HeaderElement;
            await ModalSwipeJs.InitAsync(JS, _sheetHeaderRef, _sheetRef, ModalSwipeOptions.DismissDown());
            await AiChatJs.InitScrollAreaAsync(JS);
        }
        catch (Exception ex) when (JsInvokeSafe.IsBenignJsFailure(ex))
        {
            _headerChromeInitialized = false;
        }
    }

    /// <summary>HabitinatorBoardViewport calls this when the viewport crosses the phone breakpoint. The call flips the sheet anchor.</summary>
    [JSInvokable]
    public async Task OnPhoneViewportChanged(bool isPhone)
    {
        if (_isPhoneSheet == isPhone)
        {
            return;
        }

        _isPhoneSheet = isPhone;
        await InvokeAsync(StateHasChanged);
    }

    /// <summary>Touch gestures call this method. Swipe down on the header closes the sheet.</summary>
    [JSInvokable]
    public Task OnModalSwipeDownAsync()
    {
        UiSessionState.SetAiDrawer(false);
        return Task.CompletedTask;
    }

    private void OnDrawerKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Escape")
        {
            UiSessionState.SetAiDrawer(false);
        }
    }

    private void CloseDrawer()
    {
        UiSessionState.SetAiDrawer(false);
    }

    private void HandleDrawerChanged()
    {
        if (UiSessionState.IsAiDrawerOpen)
        {
            _contentMounted = true;
            _ = InvokeAsync(OnDrawerOpenedAsync);
        }
        else
        {
            _ = InvokeAsync(OnDrawerClosedAsync);
        }
    }

    private async Task OnDrawerOpenedAsync()
    {
        await UserDay.InitializeAsync();
        await LoadPreferencesAsync();
        await LoadThreadsAsync();
        await RefreshQuickPromptsAsync();
        var pending = UiSessionState.PendingAiPrompt;
        var autoSend = UiSessionState.AutoSendPendingAiPrompt;
        if (!string.IsNullOrWhiteSpace(pending))
        {
            UiSessionState.PendingAiPrompt = null;
            UiSessionState.AutoSendPendingAiPrompt = true;
            if (!AiEnabled)
            {
                // AI is disabled, so do not populate a disabled composer or try to send.
                // The "AI is off" card in the drawer already guides the user to Settings.
                StateHasChanged();
            }
            else
            {
                _inputText = autoSend ? pending.Trim() : pending;
                StateHasChanged();
                if (autoSend)
                {
                    await SendMessageAsync();
                }
            }
        }
        else
        {
            StateHasChanged();
        }

        await AiChatJs.SafeDrawerEnterAsync(JS);
    }

    private async Task OnDrawerClosedAsync()
    {
        await AiChatJs.SafeClearActionsAsync(JS);
        await AiChatJs.SafeDrawerLeaveAsync(JS);
        StateHasChanged();
    }

    private async Task LoadPreferencesAsync()
    {
        try
        {
            _preferences = await PreferencesService.GetFastAsync();
            _preferences.Ai ??= new AiPreferences();
            _activeModel = _preferences.Ai.Model;
        }
        catch (Exception ex)
        {
            Logger?.LogDebug(ex, "AI drawer preferences load failed. Using defaults.");
            _preferences = UserPreferences.CreateDefault();
            _activeModel = _preferences.Ai.Model;
        }

        await LoadModelOptionsAsync();
    }

    private async Task LoadModelOptionsAsync()
    {
        if (_preferences is null || !_preferences.Ai.Enabled)
        {
            _modelOptions = [];
            return;
        }

        // Use the built-in catalog while the drawer is closed. The provider's remote list
        // costs a round trip on every boot, and blocks for the HTTP timeout when the server
        // is down. Opening the drawer loads the current list.
        if (!UiSessionState.IsAiDrawerOpen)
        {
            _modelOptions = [.. AiModelCatalog.GetModelsForProvider(_preferences.Ai.Provider)];
            return;
        }

        var provider = _preferences.Ai.Provider;
        try
        {
            var response = await AiService.GetModelsAsync(new AiModelsRequest
            {
                Provider = provider,
                Endpoint = _preferences.Ai.Endpoint
            });
            var available = response?.Models;
            _modelOptions = available is { Count: > 0 }
                ? available
                : AiModelCatalog.GetModelsForProvider(provider);
        }
        catch (Exception ex)
        {
            Logger?.LogDebug(ex, "AI model catalog load failed. Using the built-in list.");
            _modelOptions = [.. AiModelCatalog.GetModelsForProvider(provider)];
        }
    }

    private async Task SwitchModelAsync(string modelId)
    {
        _activeModel = modelId;
        if (_preferences is not null)
        {
            _preferences.Ai.Model = modelId;
            try
            {
                await PreferencesService.SaveAsync(_preferences);
                Snackbar.Add(Loc.Ai["Switched model to {0}", modelId], Severity.Info, o => o.VisibleStateDuration = 1500);
            }
            catch (Exception ex)
            {
                Logger?.LogWarning(ex, "Could not save the selected AI model.");
                Snackbar.Add(
                    Loc.Ai["Failed to save preferences: {0}", ex.Message],
                    Severity.Warning,
                    o => o.VisibleStateDuration = 1500);
            }
        }
        StateHasChanged();
    }

    private async Task NewThreadAsync()
    {
        ThreadStore.NewThread(_activeModel);
        await ThreadStore.PersistAsync(_threadsStorageKey);
        StateHasChanged();
        await ScrollToBottomAsync();
    }

    private async Task SwitchThreadAsync(string id)
    {
        if (!ThreadStore.SwitchThread(id))
        {
            return;
        }

        await ThreadStore.PersistAsync(_threadsStorageKey);
        StateHasChanged();
        await ScrollToBottomAsync();
    }

    private async Task RefreshQuickPromptsAsync()
    {
        try
        {
            _boardSnapshot = await BoardData.GetSnapshotAsync();
            var today = UserDay.Today;
            var overdue = _boardSnapshot.Todos.Count(t => !t.IsCompleted && t.TodoDueDate.HasValue && t.TodoDueDate.Value < today);
            var pendingDailies = _boardSnapshot.Dailies.Count(d => DailySchedule.IsDueOnDate(d, today));
            _quickPrompts.Clear();
            if (overdue > 0)
            {
                _quickPrompts.Add(new(Loc.Ai["Catch up ({0} overdue)", overdue], $"I have {overdue} overdue todos. Help me catch up, starting with the oldest.", Icons.Material.Filled.Warning));
            }
            if (pendingDailies > 0)
            {
                _quickPrompts.Add(new(Loc.Ai["Plan my day"], "Plan my day based on today dailies and active todos", Icons.Material.Filled.WbSunny));
            }
            else
            {
                _quickPrompts.Add(new(Loc.Ai["Suggest habits"], "Suggest 3 positive daily habits for better focus and health", Icons.Material.Filled.Lightbulb));
            }
            _quickPrompts.Add(new(Loc.Ai["What is pending?"], "What dailies and todos do I have left for today?", Icons.Material.Filled.Checklist));
            _quickPrompts.Add(new(Loc.Ai["Focus stats"], "Show my timer summary and focus minutes", Icons.Material.Filled.Timer));
            while (_quickPrompts.Count > 4)
            {
                _quickPrompts.RemoveAt(_quickPrompts.Count - 1);
            }
        }
        catch (Exception ex)
        {
            Logger?.LogDebug(ex, "AI quick prompt refresh failed.");
        }
    }

    private void NavigateToSettings()
    {
        UiSessionState.SetAiDrawer(false);
        UiSessionState.SettingsSectionIndex = SettingsSections.AiAssistant;
        Nav.NavigateTo("/settings");
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    private bool _disposed;

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing || _disposed)
        {
            return;
        }

        _disposed = true;
        UiSessionState.OnAiDrawerChanged -= HandleDrawerChanged;
        Session.Changed -= OnSessionChanged;
#pragma warning disable S6966 // IDisposable.Dispose cannot await CancelAsync.
        _disposeCts.Cancel();
        _streamCts?.Cancel();
#pragma warning restore S6966
        _disposeCts.Dispose();
        _streamCts?.Dispose();
        _streamCts = null;
        if (_headerComponent is not null)
        {
            _ = ModalSwipeJs.SafeDestroyAsync(JS, _sheetHeaderRef);
        }
        _ = BoardViewportJs.SafeUnwatchPhoneSheetAsync(JS);
        _sheetRef?.Dispose();
        _sheetRef = null;
    }
}
