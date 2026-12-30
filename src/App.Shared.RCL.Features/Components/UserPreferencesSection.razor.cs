#pragma warning disable S4487 // Flagged fields are read by the Razor markup part; Sonar sees this code-behind file in isolation.
using System.Globalization;

using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Microsoft.AspNetCore.Components;

using MudBlazor;

namespace App.Shared.RCL.Components;

public partial class UserPreferencesSection : IDisposable
{
    [Parameter]
    public bool ShowTitle { get; set; } = true;

    private TimeSpan? _dayStart;
    private string _displayName = string.Empty;
    private string _datePreview = string.Empty;
    private string _timeZoneSelection = "Auto";
    private string _detectedTimeZoneLabel = "";
    private const string AutoTimeZoneValue = "Auto";
    private string? _displayNameError;
    private string? _dateFormatError;
    private bool _useSystemTheme = true;
    private string _pinnedThemeBtnLabel = Loc.Settings["Light mode"];
    private Variant _pinnedThemeBtnVariant = Variant.Outlined;
    private string _themeStatusText = string.Empty;

    private readonly List<(string Id, string Label)> _timeZones = [];
    private bool _timeZonesLoading;
    private static List<(string Id, string Label)>? _cachedTimeZones;
    private static readonly Lock _timeZoneCacheLock = new();
    private bool _timeZonesLoadInFlight;
    private volatile bool _disposed;

    protected override void ApplyModel(UserPreferences preferences)
    {
        Model = Clone(preferences);
        _dayStart = Model.DayStartLocalTime;
        _displayName = Model.DisplayName ?? string.Empty;
        _timeZoneSelection = string.IsNullOrWhiteSpace(Model.TimeZoneOverrideId)
            ? AutoTimeZoneValue
            : Model.TimeZoneOverrideId;
        _useSystemTheme = Model.Theme == AppTheme.System;
        UpdatePinnedThemeState();
        _detectedTimeZoneLabel = TimeZoneService.TimeZoneId ?? Loc.Settings["Unknown"];
        UpdateTimeZoneList();
        UpdateDatePreview();
        ApplyTimeZoneOverride();
        EnsureTimeZonesAsync();
    }

    protected override void OnPreferencesSaved()
    {
        ApplyTimeZoneOverride();
    }

    private void UpdateTimeZoneList()
    {
        lock (_timeZoneCacheLock)
        {
            if (_cachedTimeZones is not null)
            {
                _timeZones.Clear();
                _timeZones.AddRange(_cachedTimeZones);
                _timeZonesLoading = false;
                return;
            }
        }

        // The select renders with Auto only until the full list arrives.
        // This keeps the first paint fast.
        _timeZones.Clear();
        _timeZonesLoading = true;
    }

    private void EnsureTimeZonesAsync()
    {
        if (_disposed)
        {
            return;
        }

        lock (_timeZoneCacheLock)
        {
            if (_cachedTimeZones is not null || _timeZonesLoadInFlight)
            {
                return;
            }

            _timeZonesLoadInFlight = true;
        }

        _ = LoadTimeZonesInBackgroundAsync();
    }

    private async Task LoadTimeZonesInBackgroundAsync()
    {
        try
        {
            List<(string Id, string Label)> built;
            try
            {
                built = await Task.Run(BuildTimeZoneList, CancellationToken.None);
            }
            catch (Exception)
            {
                await InvokeTimeZoneUpdateAsync(() => _timeZonesLoading = false);
                return;
            }

            CacheTimeZones(built);

            await InvokeTimeZoneUpdateAsync(() =>
            {
                _timeZones.Clear();
                _timeZones.AddRange(built);
                _timeZonesLoading = false;
            });
        }
        finally
        {
            lock (_timeZoneCacheLock)
            {
                _timeZonesLoadInFlight = false;
            }
        }
    }

    private static void CacheTimeZones(List<(string Id, string Label)> timeZones)
    {
        lock (_timeZoneCacheLock)
        {
            _cachedTimeZones = timeZones;
        }
    }

    private async Task InvokeTimeZoneUpdateAsync(Action update)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await InvokeAsync(() =>
            {
                if (_disposed)
                {
                    return;
                }

                update();
                StateHasChanged();
            });
        }
        catch (ObjectDisposedException)
        {
            // The component was disposed while time zones were loading.
        }
        catch (InvalidOperationException)
        {
            // No renderer is attached during prerender or after disposal.
        }
    }

    private static List<(string Id, string Label)> BuildTimeZoneList()
    {
        var list = new List<(string Id, string Label)>();
        foreach (var tz in TimeZoneInfo.GetSystemTimeZones())
        {
            // IANA ids already read well, like Europe/Budapest, and fit the closed select.
            // Windows ids do not, so those zones keep their display name.
            var label = tz.Id.Contains('/', StringComparison.Ordinal) ? tz.Id : tz.DisplayName;
            list.Add((tz.Id, label));
        }

        return list;
    }

    private static bool TryFormatDate(string format, out string preview)
    {
        try
        {
            preview = DateTime.Now.ToString(format, CultureInfo.CurrentCulture);
            return true;
        }
        catch (FormatException)
        {
            preview = string.Empty;
            return false;
        }
    }

    private void UpdateDatePreview()
    {
        if (Model is null)
        {
            return;
        }
        _dateFormatError = null;
        if (TryFormatDate(Model.DateFormat, out var preview))
        {
            _datePreview = preview;
        }
        else
        {
            _datePreview = Loc.Settings["Invalid format"];
            _dateFormatError = Loc.Settings["Date format is not valid."];
        }
    }

    private void ApplyTimeZoneOverride()
    {
        TimeZoneService.SetOverride(Model?.TimeZoneOverrideId);
    }

    private void OnDisplayNameChanged(string value)
    {
        if (Model is null)
        {
            return;
        }
        // Strip Zalgo characters silently before storing - the sanitised value is
        // what the user will see after blur, which makes the effect self-evident.
        var sanitized = ZalgoSanitizer.Sanitize(value);
        _displayName = sanitized ?? string.Empty;
        Model.DisplayName = string.IsNullOrWhiteSpace(sanitized) ? null : sanitized.Trim();
        _displayNameError = null;
    }

    // Users pick a date format by example. They do not type a raw pattern string.
    private static readonly string[] DateFormatPresets =
    [
        "yyyy/MM/dd",
        "dd MMM yyyy",
        "MMM dd, yyyy",
        "dd.MM.yyyy",
        "MM/dd/yyyy",
        "yyyy-MM-dd",
    ];

    private static string FormatDateExample(string pattern) =>
        DateTime.Now.ToString(pattern, CultureInfo.CurrentCulture);

    private async Task OnDateFormatChanged(string value)
    {
        if (Model is null)
        {
            return;
        }
        Model.DateFormat = value;
        UpdateDatePreview();
        // AutoSaveAsync re-validates, so an invalid pattern still blocks the save.
        await AutoSaveAsync();
    }


    private async Task OnDayStartChanged(TimeSpan? value)
    {
        if (Model is null || value is null)
        {
            return;
        }
        _dayStart = value;
        Model.DayStartLocalTime = value.Value;
        await AutoSaveAsync();
    }

    private async Task OnWeekStartChanged(DayOfWeek value)
    {
        if (Model is null)
        {
            return;
        }
        Model.WeekStartDay = value;
        await AutoSaveAsync();
    }

    private async Task OnTimeZoneChanged(string value)
    {
        if (Model is null)
        {
            return;
        }
        _timeZoneSelection = value;
        Model.TimeZoneOverrideId = value == AutoTimeZoneValue ? null : value;
        await AutoSaveAsync();
    }

    private async Task OnUseSystemThemeChanged(bool useSystem)
    {
        if (Model is null)
        {
            return;
        }
        _useSystemTheme = useSystem;
        if (useSystem)
        {
            Model.Theme = AppTheme.System;
        }
        else
        {
            // Pin to dark mode, the app default, when unpinning from system. User can toggle with button
            Model.Theme = AppTheme.Dark;
        }
        UpdatePinnedThemeState();
        await AutoSaveAsync();
    }

    private async Task TogglePinnedTheme()
    {
        if (Model is null)
        {
            return;
        }
        Model.Theme = Model.Theme == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark;
        UpdatePinnedThemeState();
        await AutoSaveAsync();
    }

    private void UpdatePinnedThemeState()
    {
        if (Model is null)
        {
            return;
        }
        if (Model.Theme == AppTheme.System)
        {
            _useSystemTheme = true;
            _pinnedThemeBtnLabel = Loc.Settings["Switch theme"];
            _pinnedThemeBtnVariant = Variant.Outlined;
            _themeStatusText = Loc.Settings["Following system preference"];
        }
        else
        {
            _useSystemTheme = false;
            _pinnedThemeBtnLabel = Model.Theme == AppTheme.Dark ? Loc.Settings["Light mode"] : Loc.Settings["Dark mode"];
            _pinnedThemeBtnVariant = Variant.Filled;
            _themeStatusText = Model.Theme == AppTheme.Dark ? Loc.Settings["Dark theme, pinned"] : Loc.Settings["Light theme, pinned"];
        }
    }

    private async Task OnEnableKeyboardShortcutsChanged(bool value)
    {
        if (Model is null)
        {
            return;
        }
        Model.EnableKeyboardShortcuts = value;
        await AutoSaveAsync();
    }

    private async Task OnStreakDisplayModeChanged(StreakDisplayMode value)
    {
        if (Model is null)
        {
            return;
        }
        Model.StreakDisplayMode = value;
        await AutoSaveAsync();
    }

    private async Task OnHideStatsNumbersChanged(bool value)
    {
        if (Model is null)
        {
            return;
        }
        Model.HideStatsNumbers = value;
        await AutoSaveAsync();
    }

    private async Task ShowHelpAsync()
    {
        await DialogService.ShowAsync<HelpDialog>(string.Empty, DialogDefaults.Wide);
    }

    protected override bool ValidateInputs()
    {
        _displayNameError = null;
        _dateFormatError = null;

        if (Model is null)
        {
            return false;
        }

        Model.Normalize();

        if (!string.IsNullOrWhiteSpace(Model.DisplayName) && Model.DisplayName.Length > 40)
        {
            _displayNameError = Loc.Settings["Display name must be 40 characters or fewer."];
        }

        if (!TryFormatDate(Model.DateFormat, out _))
        {
            _dateFormatError = Loc.Settings["Date format is not valid."];
        }

        return _displayNameError is null && _dateFormatError is null;
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing || _disposed)
        {
            return;
        }

        _disposed = true;
    }
}
