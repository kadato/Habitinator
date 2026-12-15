using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.CommandPalette;
using App.Shared.RCL.Services.Js;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.JSInterop;

using MudBlazor;

namespace App.Shared.RCL.Components.Layout;

/// <summary>
///     Shared theme engine for the web and MAUI main layouts: preferences loading, dark-mode
///     resolution and watch, HTML theme sync, keyboard shortcut wiring, and first-render script
///     initialization. Hosts override the platform-specific parts
///     <see cref="GetSystemDarkMode" /> and <see cref="SyncNativeThemeAsync" />.
/// </summary>
public abstract class ThemeLayoutBase : LayoutComponentBase, IDisposable
{
    [Inject] protected IUserPreferencesService PreferencesService { get; set; } = default!;
    [Inject] protected IUserDateFormatService DateFormatService { get; set; } = default!;
    [Inject] protected IJSRuntime JS { get; set; } = default!;
    [Inject] protected NavigationManager Nav { get; set; } = default!;
    [Inject] protected ICommandPaletteService CommandPalette { get; set; } = default!;
    [Inject] protected BoardUiSessionState UiSessionState { get; set; } = default!;
    [Inject] protected GlobalTimerService TimerService { get; set; } = default!;
    [Inject] protected IUndoService UndoService { get; set; } = default!;

    protected UserPreferences? Preferences { get; set; }
    protected bool IsDarkMode { get; set; } = true;
    protected MudThemeProvider? MudThemeProviderRef { get; set; }
    protected DotNetObjectReference<ThemeLayoutBase>? LayoutSelfRef { get; set; }
    private bool _globalScriptsInitialized;
    private bool _themeResolved;

    /// <summary>
    /// On web, the layout pushes one history entry for each overlay. The OS back
    /// gesture then closes the top overlay instead of leaving the page. MAUI
    /// forwards the native press to .NET and keeps no history entries.
    /// </summary>
    protected virtual bool UseHistoryBack => false;

    protected override void OnInitialized()
    {
        PreferencesService.Changed += OnPreferencesChanged;
        Nav.LocationChanged += OnLocationChanged;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        // 1. Resolve the theme first if OnInitializedAsync has not already resolved it.
        if (!_themeResolved)
        {
            await ResolveThemeAsync();
        }

        // 2. Remove the loading bar and start sync without waiting for system theme
        //    watchers or non-critical script downloads.
        var watchThemeTask = WatchSystemThemeAsync();
        var scriptsTask = InitializeScriptsAsync();
        await OnAfterFirstRenderAsync();
        await Task.WhenAll(watchThemeTask, scriptsTask);
    }

    protected async Task InitializeThemeAsync()
    {
        if (!_themeResolved)
        {
            await ResolveThemeAsync();
        }

        await WatchSystemThemeAsync();
    }

    private async Task WatchSystemThemeAsync()
    {
        try
        {
            if (MudThemeProviderRef != null)
            {
                await MudThemeProviderRef.WatchSystemDarkModeAsync(OnSystemPreferenceChanged);
            }
        }
        catch
        {
            // Ignore theme watcher failures, e.g. during prerendering.
        }
    }

    protected async Task InitializeScriptsAsync()
    {
        try
        {
            await Task.WhenAll(
                ScriptLoaderJs.LoadAsync(JS, ScriptLoaderJs.BoardVisibility),
                ScriptLoaderJs.LoadAsync(JS, ScriptLoaderJs.DialogLabel),
                ScriptLoaderJs.LoadAsync(JS, ScriptLoaderJs.CommandPalette),
                ScriptLoaderJs.LoadAsync(JS, ScriptLoaderJs.MobileBack));
            LayoutSelfRef = DotNetObjectReference.Create(this);
            await JS.InvokeVoidAsync("HabitinatorMobileBack.init", LayoutSelfRef, UseHistoryBack);
            await KeyboardShortcutsJs.StartGlobalAsync(JS, LayoutSelfRef);
            _globalScriptsInitialized = true;
            await SyncKeyboardShortcutsEnabledAsync();
        }
        catch (Exception ex) when (JsInvokeSafe.IsBenignJsFailure(ex))
        {
            // Ignore JS/shortcut initialization errors, e.g. during prerendering or on test hosts.
        }
    }

    [JSInvokable]
    public void OnCmdKPressed()
    {
        CommandPalette.Toggle();
    }

    /// <summary>
    /// Closes the top overlay. The handler checks the command palette first,
    /// then the AI drawer, then the top Mud dialog or menu popover. The web
    /// history code calls this on popstate. The MAUI back handler calls this too.
    /// </summary>
    /// <returns>True when an overlay was open and a close started.</returns>
    [JSInvokable]
    public async Task OnHistoryBackAsync()
    {
        await CloseTopOverlayAsync();
    }

    protected async Task<bool> CloseTopOverlayAsync()
    {
        if (CommandPalette.IsOpen)
        {
            CommandPalette.Close();
            return true;
        }

        if (UiSessionState.IsAiDrawerOpen)
        {
            UiSessionState.SetAiDrawer(false);
            return true;
        }

        try
        {
            return await JS.InvokeAsync<bool>("HabitinatorMobileBack.tryCloseTopOverlay");
        }
        catch
        {
            // JS is unavailable during prerendering or in unit tests.
            return false;
        }
    }

    [JSInvokable]
    public void OnEscapePressed()
    {
        if (CommandPalette.IsOpen)
        {
            CommandPalette.Close();
        }
    }

    [JSInvokable]
    public async Task OnShortcutAction(string action)
    {
        try
        {
            switch (action)
            {
                case "create-habit":
                    await CommandPalette.CreateItemAsync(BoardSection.Habit);
                    break;
                case "create-daily":
                    await CommandPalette.CreateItemAsync(BoardSection.Daily);
                    break;
                case "create-todo":
                    await CommandPalette.CreateItemAsync(BoardSection.Todo);
                    break;
                case "nav-board":
                    Nav.NavigateTo("/");
                    break;
                case "nav-upcoming":
                    Nav.NavigateTo("/upcoming");
                    break;
                case "nav-stats":
                    Nav.NavigateTo("/stats");
                    break;
                case "nav-settings":
                    Nav.NavigateTo("/settings");
                    break;
                case "toggle-timer":
                    if (TimerService.IsRunning)
                    {
                        TimerService.Pause();
                    }
                    else
                    {
                        TimerService.Start();
                    }
                    break;
                case "undo":
                    if (UndoService.CanUndo)
                    {
                        await UndoService.UndoAsync();
                    }
                    break;
                case "help":
                    await CommandPalette.ShowHelpAsync();
                    break;
            }
        }
        catch (Exception ex) when (JsInvokeSafe.IsBenignJsFailure(ex))
        {
            // Ignore shortcut failures during navigation or disposal.
        }
    }

    [JSInvokable]
    public async Task OnCtrlZPressed()
    {
        try
        {
            if (UndoService.CanUndo)
            {
                await UndoService.UndoAsync();
            }
        }
        catch (Exception ex) when (JsInvokeSafe.IsBenignJsFailure(ex))
        {
            // Ignore shortcut failures during navigation or disposal.
        }
    }

    [JSInvokable]
    public async Task OnRedoPressed()
    {
        try
        {
            if (UndoService.CanRedo)
            {
                await UndoService.RedoAsync();
            }
        }
        catch (Exception ex) when (JsInvokeSafe.IsBenignJsFailure(ex))
        {
            // Ignore shortcut failures during navigation or disposal.
        }
    }

    protected virtual Task OnAfterFirstRenderAsync() => Task.CompletedTask;

    private void OnLocationChanged(object? sender, LocationChangedEventArgs e)
    {
        // Navigation closes overlays that the history code tracks. Sync the
        // counter here. Do not touch history, or stale entries break back navigation.
        _ = SafeSyncBackStateAsync();
        _ = InvokeAsync(StateHasChanged);
    }

    private async Task SafeSyncBackStateAsync()
    {
        try
        {
            await JS.InvokeVoidAsync("HabitinatorMobileBack.syncAfterNavigation");
        }
        catch
        {
            // Best effort. Missing JS only affects the back-gesture counter.
        }
    }

    private void OnPreferencesChanged(object? sender, EventArgs e)
    {
        _ = InvokeAsync(LoadPreferencesAsync);
    }

    protected async Task LoadPreferencesAsync()
    {
        try
        {
            Preferences = await PreferencesService.GetFastAsync();
            DateFormatService.ApplyFromPreferences(Preferences);
            await ResolveThemeAsync();
            if (_globalScriptsInitialized)
            {
                await SyncKeyboardShortcutsEnabledAsync();
            }
        }
        catch (Exception ex) when (JsInvokeSafe.IsBenignJsFailure(ex) || ex is HttpRequestException)
        {
            // Keep existing theme and preferences if storage or network fails.
        }
    }

    protected async Task SyncKeyboardShortcutsEnabledAsync()
    {
        if (Preferences is null)
        {
            return;
        }

        await KeyboardShortcutsJs.SafeSetEnabledAsync(JS, Preferences.EnableKeyboardShortcuts);
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Boolean JS interop return value is primitive and trim-safe.")]
    protected async Task SyncHtmlThemeAsync()
    {
        try
        {
            // Skip the JS call and view transition when the inline head script already
            // applied the matching class on the root element.
            if (JS is IJSInProcessRuntime sync)
            {
                var matches = IsDarkMode
                    ? sync.Invoke<bool>("habitinatorTheme.isDark")
                    : sync.Invoke<bool>("habitinatorTheme.isLight");
                if (matches)
                {
                    await SyncNativeThemeAsync(IsDarkMode);
                    return;
                }
            }

            await JS.InvokeVoidAsync("habitinatorSetTheme", IsDarkMode ? "dark" : "light");
            await SyncNativeThemeAsync(IsDarkMode);
        }
        catch
        {
            // Ignore if JS is not available, e.g. during prerendering.
        }
    }

    protected async Task ResolveThemeAsync()
    {
        if (Preferences is null)
        {
            return;
        }

        var previous = IsDarkMode;
        if (Preferences.Theme == AppTheme.Light)
        {
            IsDarkMode = false;
        }
        else if (Preferences.Theme == AppTheme.Dark)
        {
            IsDarkMode = true;
        }
        else // System
        {
            IsDarkMode = MudThemeProviderRef != null
                ? await MudThemeProviderRef.GetSystemDarkModeAsync()
                : GetSystemDarkMode();
        }

        _themeResolved = true;
        await SyncHtmlThemeAsync();
        if (IsDarkMode != previous)
        {
            await InvokeAsync(StateHasChanged);
        }
    }

    protected async Task OnSystemPreferenceChanged(bool isDarkMode)
    {
        // MudThemeProvider observes the OS theme itself and pushes the new value
        // through the two-way IsDarkMode binding before this callback runs. Put an
        // explicit Light or Dark choice back, or the palette drifts to the OS theme
        // while the html class stays pinned, and leaves a half-switched page.
        IsDarkMode = Preferences?.Theme switch
        {
            AppTheme.Light => false,
            AppTheme.Dark => true,
            _ => isDarkMode
        };

        await SyncHtmlThemeAsync();
        StateHasChanged();
    }

    /// <summary>Reads the OS dark-mode preference. Platform-specific: JS matchMedia on web, MAUI app theme on mobile.</summary>
    protected abstract bool GetSystemDarkMode();

    /// <summary>Applies the resolved theme outside Blazor. Web is a no-op. MAUI syncs the native status bar.</summary>
    protected virtual Task SyncNativeThemeAsync(bool isDarkMode) => Task.CompletedTask;

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing)
        {
            return;
        }

        PreferencesService.Changed -= OnPreferencesChanged;
        Nav.LocationChanged -= OnLocationChanged;
        LayoutSelfRef?.Dispose();
    }
}
