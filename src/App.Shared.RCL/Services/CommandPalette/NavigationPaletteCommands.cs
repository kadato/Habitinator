using App.Shared.RCL.Components;
using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;

using Microsoft.AspNetCore.Components;

using MudBlazor;

namespace App.Shared.RCL.Services.CommandPalette;

/// <summary>Navigation, dialogs, theme, and preference commands.</summary>
internal sealed class NavigationPaletteCommands(
    NavigationManager nav,
    IBoardReadService boardData,
    IUserPreferencesService preferences,
    PaletteHostCallbacks host,
    IUserTimeZoneService? timeZoneService = null)
{
    private readonly NavigationManager _nav = nav;
    private readonly IBoardReadService _boardData = boardData;
    private readonly IDialogService _dialogs = host.Dialogs;
    private readonly IUserPreferencesService _preferences = preferences;
    private readonly IUserNotifier _notifier = host.Notifier;
    private readonly Action _close = host.Close;
    private readonly Func<Task> _notifyRefresh = host.NotifyRefresh;
    private readonly BoardUiSessionState? _uiSession = host.UiSession;
    private readonly IUserTimeZoneService? _timeZoneService = timeZoneService;
    private readonly IUserDayService? _userDay = host.UserDay;

    private const string NavigationCategory = CommandPaletteCategories.Navigation;
    private const string AppearanceCategory = CommandPaletteCategories.Appearance;
    private const string SettingsPath = "/settings";
    private const string KwTheme = "theme";

    public void AddNavigationCommands(List<CommandItem> list)
    {
        list.Add(new(
            Id: "nav-board",
            Title: Loc.Board["Board"],
            Subtitle: Loc.Board["Overview of habits, dailies, and to-dos"],
            Category: NavigationCategory,
            Icon: Icons.Material.Filled.SpaceDashboard,
            ShortcutBadge: "G B",
            Action: () => NavigateAsync("/"),
            Keywords: ["board", "home", "main", "habits", "dailies", "todos"]));

        list.Add(new(
            Id: "nav-stats",
            Title: Loc.Board["Statistics"],
            Subtitle: Loc.Board["Activity heatmap, history, and completions"],
            Category: NavigationCategory,
            Icon: Icons.Material.Filled.BarChart,
            ShortcutBadge: "G S",
            Action: () => NavigateAsync("/stats"),
            Keywords: ["stats", "statistics", "charts", "history", "analytics"]));

        list.Add(new(
            Id: "nav-upcoming",
            Title: Loc.Board["Upcoming"],
            Subtitle: Loc.Board["Dailies and to-dos due over the next 7 days"],
            Category: NavigationCategory,
            Icon: Icons.Material.Filled.CalendarMonth,
            ShortcutBadge: "G U",
            Action: () => NavigateAsync("/upcoming"),
            Keywords: ["upcoming", "calendar", "schedule", "due", "next", "week"]));

        list.Add(new(
            Id: "nav-upcoming-today",
            Title: Loc.Board["Upcoming today"],
            Subtitle: Loc.Board["Open Upcoming on today's agenda"],
            Category: NavigationCategory,
            Icon: Icons.Material.Filled.Today,
            Action: OpenUpcomingTodayAsync,
            Keywords: ["upcoming", "today", "agenda", "plan"]));

        list.Add(new(
            Id: "nav-upcoming-overdue",
            Title: Loc.Board["Upcoming overdue"],
            Subtitle: Loc.Board["Open Upcoming to catch up on overdue to-dos"],
            Category: NavigationCategory,
            Icon: Icons.Material.Filled.WarningAmber,
            Action: () => NavigateAsync("/upcoming#upcoming-overdue"),
            Keywords: ["upcoming", "overdue", "late", "catchup", "todos"]));

        if (_uiSession is not null)
        {
            list.Add(new(
                Id: "nav-ai-assistant",
                Title: Loc.Board["AI assistant"],
                Subtitle: Loc.Board["Chat with your board helper and habit coach"],
                Category: NavigationCategory,
                Icon: Icons.Material.Filled.SmartToy,
                Action: () =>
                {
                    _close();
                    _uiSession.SetAiDrawer(true);
                    return Task.CompletedTask;
                },
                Keywords: ["ai", "assistant", "coach", "chat", "mcp", "opencode", "llm", "plan"]));
        }

        list.Add(new(
            Id: "nav-settings",
            Title: Loc.Board["Settings"],
            Subtitle: Loc.Board["Preferences, appearance, notifications"],
            Category: NavigationCategory,
            Icon: Icons.Material.Filled.Settings,
            ShortcutBadge: "G P",
            Action: () => NavigateAsync(SettingsPath),
            Keywords: ["settings", "preferences", "config", "account", "profile"]));

        list.Add(new(
            Id: "nav-settings-timer",
            Title: Loc.Board["Timer settings"],
            Subtitle: Loc.Board["Work and break lengths for the focus timer"],
            Category: NavigationCategory,
            Icon: Icons.Material.Filled.Timer,
            Action: () => NavigateToSettingsAsync(SettingsSections.Timer),
            Keywords: ["timer", "pomodoro", "focus", "break", "work"]));

        list.Add(new(
            Id: "nav-settings-account",
            Title: Loc.Board["Account and data settings"],
            Subtitle: Loc.Board["Session, password, export, import, and account deletion"],
            Category: NavigationCategory,
            Icon: Icons.Material.Filled.ManageAccounts,
            Action: () => NavigateToSettingsAsync(SettingsSections.Account),
            Keywords: ["account", "password", "export", "import", "backup"]));

        list.Add(new(
            Id: "nav-settings-notifications",
            Title: Loc.Board["Notification settings"],
            Subtitle: Loc.Board["Reminders, alerts, and quiet hours"],
            Category: NavigationCategory,
            Icon: Icons.Material.Filled.Notifications,
            Action: () => NavigateToSettingsAsync(SettingsSections.Notifications),
            Keywords: ["notifications", "alerts", "reminders", "sound"]));

        list.Add(new(
            Id: "nav-mcp-setup",
            Title: Loc.Board["Connect external AI (MCP)"],
            Subtitle: Loc.Board["Get a token and configs for Claude, OpenCode, Hermes"],
            Category: NavigationCategory,
            Icon: Icons.Material.Filled.Hub,
            Action: () => NavigateToMcpSetupAsync(),
            Keywords: ["mcp", "opencode", "hermes", "claude", "cursor", "vscode", "token", "external", "connect", "setup"]));
    }

    public void AddArchiveCommand(List<CommandItem> list)
    {
        list.Add(new(
            Id: "action-archive",
            Title: Loc.Board["Open archive"],
            Subtitle: Loc.Board["Browse and restore archived board items"],
            Category: CommandPaletteCategories.Actions,
            Icon: Icons.Material.Filled.Archive,
            Action: OpenArchiveAsync,
            Keywords: ["archive", "archived", "restore", "history"]));
    }

    public void AddTagManagerCommand(List<CommandItem> list)
    {
        list.Add(new(
            Id: "action-tags",
            Title: Loc.Board["Manage tags"],
            Subtitle: Loc.Board["Rename, merge, or delete tags across the board"],
            Category: CommandPaletteCategories.Actions,
            Icon: Icons.Material.Filled.Label,
            Action: OpenTagManagerAsync,
            Keywords: ["tags", "labels", "rename", "merge", "delete", "organize"]));
    }

    public void AddHelpCommand(List<CommandItem> list)
    {
        list.Add(new(
            Id: "nav-help",
            Title: Loc.Board["Keyboard shortcuts and quick add"],
            Subtitle: Loc.Board["See every shortcut and the inline add syntax"],
            Category: CommandPaletteCategories.Help,
            Icon: Icons.Material.Filled.Keyboard,
            ShortcutBadge: "?",
            Action: ShowHelpAsync,
            Keywords: ["help", "shortcuts", "keyboard", "keys", "cheat", "sheet", "quick", "add", "syntax", "tags", "due", "urgent"]));
    }

    public async Task ShowHelpAsync()
    {
        _close();
        await _dialogs.ShowAsync<HelpDialog>(string.Empty, DialogDefaults.Wide);
    }

    public void AddYesterdayRetroCommand(List<CommandItem> list)
    {
        list.Add(new(
            Id: "action-yesterday-retro",
            Title: Loc.Board["Yesterday's dailies check-in"],
            Subtitle: Loc.Board["Review and backdate unfinished dailies from yesterday"],
            Category: CommandPaletteCategories.Actions,
            Icon: Icons.Material.Filled.History,
            Action: OpenYesterdayRetroAsync,
            Keywords: ["yesterday", "retro", "dailies", "checkin", "backdate", "review"]));
    }

    public void AddAppearanceCommands(List<CommandItem> list)
    {
        list.Add(new(
            Id: "theme-dark",
            Title: Loc.Board["Dark theme"],
            Subtitle: Loc.Board["Switch app appearance to dark mode"],
            Category: AppearanceCategory,
            Icon: Icons.Material.Filled.DarkMode,
            Action: () => SetThemeAsync(AppTheme.Dark),
            Keywords: [KwTheme, "dark", "mode", "color", "night"]));

        list.Add(new(
            Id: "theme-light",
            Title: Loc.Board["Light theme"],
            Subtitle: Loc.Board["Switch app appearance to light mode"],
            Category: AppearanceCategory,
            Icon: Icons.Material.Filled.LightMode,
            Action: () => SetThemeAsync(AppTheme.Light),
            Keywords: [KwTheme, "light", "mode", "color", "day"]));

        list.Add(new(
            Id: "theme-system",
            Title: Loc.Board["System theme"],
            Subtitle: Loc.Board["Sync app appearance with operating system"],
            Category: AppearanceCategory,
            Icon: Icons.Material.Filled.SettingsBrightness,
            Action: () => SetThemeAsync(AppTheme.System),
            Keywords: [KwTheme, "system", "auto", "os"]));

        list.Add(new(
            Id: "pref-toggle-shortcuts",
            Title: Loc.Board["Toggle keyboard shortcuts"],
            Subtitle: Loc.Board["Enable or disable global hotkeys across the app"],
            Category: AppearanceCategory,
            Icon: Icons.Material.Filled.Keyboard,
            Action: ToggleKeyboardShortcutsAsync,
            Keywords: ["keyboard", "shortcuts", "hotkeys", "keys"]));
    }

    public void AddAiPromptCommands(List<CommandItem> list)
    {
        if (_uiSession is null)
        {
            return;
        }

        list.Add(new(
            Id: "ai-prompt-plan",
            Title: Loc.Board["Ask AI to plan my day"],
            Subtitle: Loc.Board["Open the assistant with a day-planning prompt"],
            Category: CommandPaletteCategories.AiAssistant,
            Icon: Icons.Material.Filled.WbSunny,
            Action: () =>
            {
                _close();
                _uiSession.PendingAiPrompt = "Plan my day based on today dailies and active todos";
                _uiSession.SetAiDrawer(true);
                return Task.CompletedTask;
            },
            Keywords: ["ai", "plan", "day", "schedule", "assistant"]));

        list.Add(new(
            Id: "ai-prompt-review",
            Title: Loc.Board["Ask AI for overdue review"],
            Subtitle: Loc.Board["Open the assistant with overdue and pending review"],
            Category: CommandPaletteCategories.AiAssistant,
            Icon: Icons.Material.Filled.Checklist,
            Action: () =>
            {
                _close();
                _uiSession.PendingAiPrompt = "What dailies and todos do I have left for today, including overdue?";
                _uiSession.SetAiDrawer(true);
                return Task.CompletedTask;
            },
            Keywords: ["ai", "review", "overdue", "pending", "assistant"]));
    }

    public Task NavigateAsync(string path)
    {
        _close();
        _nav.NavigateTo(path);
        return Task.CompletedTask;
    }

    private Task NavigateToSettingsAsync(int sectionIndex)
    {
        if (_uiSession is not null)
        {
            _uiSession.SettingsSectionIndex = sectionIndex;
        }

        return NavigateAsync(SettingsPath);
    }

    private Task NavigateToMcpSetupAsync() => NavigateToSettingsAsync(SettingsSections.Integrations);

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "MudBlazor creates the dialog from its Type. Every dialog class is rooted in TrimmerRoots.xml.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2111",
        Justification = "MudBlazor creates the dialog from its Type. Every dialog class is rooted in TrimmerRoots.xml.")]
    private async Task OpenArchiveAsync()
    {
        _close();
        await _dialogs.ShowAsync<ArchivedItemsDialog>(string.Empty, DialogDefaults.Wide);
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "MudBlazor creates the dialog from its Type. Every dialog class is rooted in TrimmerRoots.xml.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2111",
        Justification = "MudBlazor creates the dialog from its Type. Every dialog class is rooted in TrimmerRoots.xml.")]
    private async Task OpenTagManagerAsync()
    {
        _close();
        await _dialogs.ShowAsync<TagManagerDialog>(string.Empty, DialogDefaults.Wide);
    }
    private async Task SetThemeAsync(AppTheme theme)
    {
        _close();
        try
        {
            var prefs = await _preferences.GetAsync();
            if (prefs.Theme != theme)
            {
                prefs.Theme = theme;
                await _preferences.SaveAsync(prefs);
                await _notifier.NotifyAsync(Loc.Board["Theme set to {0}.", theme], Severity.Success);
            }
        }
        catch (Exception ex)
        {
            await _notifier.NotifyAsync(Loc.System["Couldn't save: {0}", ex.Message], Severity.Error);
        }
    }
    private async Task OpenUpcomingTodayAsync()
    {
        var today = _userDay?.Today ?? DailySchedule.LocalToday();
        await NavigateAsync($"/upcoming?date={today:yyyy-MM-dd}");
    }

    private async Task OpenYesterdayRetroAsync()
    {
        _close();
        try
        {
            var snapshot = await _boardData.GetSnapshotAsync();
            // Use the same calendar the board uses. The manual check-in then agrees with
            // the automatic prompt about which day is "yesterday".
            var today = _userDay?.Today ?? DailySchedule.LocalToday();
            var missed = DailySchedule.GetYesterdayUncompletedDailies(snapshot.Dailies, today, _timeZoneService);

            if (missed.Count == 0)
            {
                await _notifier.NotifyAsync(Loc.Board["No uncompleted dailies found for yesterday."], Severity.Info);
                return;
            }

            var yesterdayDate = today.AddDays(-1);
            var parameters = new DialogParameters<DailyYesterdayRetroDialog>
            {
                { x => x.DueOn, yesterdayDate },
                { x => x.Items, missed }
            };
            var dialog = await _dialogs.ShowAsync<DailyYesterdayRetroDialog>(string.Empty, parameters, DialogDefaults.SmallEditorNoEscape);
            await dialog.Result;
            await _notifyRefresh();
        }
        catch
        {
            await _notifier.NotifyAsync(Loc.Board["Couldn't open yesterday's dailies check-in."], Severity.Error);
        }
    }

    private async Task ToggleKeyboardShortcutsAsync()
    {
        _close();
        try
        {
            var prefs = await _preferences.GetAsync();
            prefs.EnableKeyboardShortcuts = !prefs.EnableKeyboardShortcuts;
            await _preferences.SaveAsync(prefs);
            await _notifier.NotifyAsync(
                prefs.EnableKeyboardShortcuts ? Loc.Board["Keyboard shortcuts enabled."] : Loc.Board["Keyboard shortcuts disabled."],
                Severity.Info);
        }
        catch (Exception ex)
        {
            await _notifier.NotifyAsync(Loc.System["Couldn't save: {0}", ex.Message], Severity.Error);
        }
    }
}
