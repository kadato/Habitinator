#pragma warning disable S4487 // Flagged fields are read by the Razor markup part; Sonar sees this code-behind file in isolation.
using System.Globalization;

using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Microsoft.AspNetCore.Components;

using MudBlazor;

namespace App.Shared.RCL.Components;

public partial class UserPreferencesSection
{
    [Parameter]
    public bool ShowTitle { get; set; } = true;

    private TimeSpan? _dayStart;
    private string _displayName = string.Empty;
    private string _datePreview = string.Empty;
    private string _timeZoneSelection = "Auto";
    private string _detectedTimeZoneLabel = "";
    private string _resolvedTimeZoneLabel = "";
    private const string AutoTimeZoneValue = "Auto";
    private string? _displayNameError;
    private string? _dateFormatError;
    private string? _dayStartError;
    private bool _useSystemTheme = true;
    private string _pinnedThemeBtnLabel = "Light mode";
    private Variant _pinnedThemeBtnVariant = Variant.Outlined;
    private string _themeStatusText = string.Empty;

    private readonly List<(string Id, string Label)> _timeZones = [];
    private bool _timeZonesLoading;
    private static List<(string Id, string Label)>? _cachedTimeZones;
    private static readonly Lock _timeZoneCacheLock = new();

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
        _detectedTimeZoneLabel = TimeZoneService.TimeZoneId ?? "Unknown";
        UpdateTimeZoneList();
        UpdateDatePreview();
        UpdateResolvedTimeZoneLabel();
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
        lock (_timeZoneCacheLock)
        {
            if (_cachedTimeZones is not null)
            {
                return;
            }
        }

        _ = LoadTimeZonesInBackgroundAsync();
    }

    private async Task LoadTimeZonesInBackgroundAsync()
    {
        List<(string Id, string Label)> built;
        try
        {
            built = await Task.Run(BuildTimeZoneList, CancellationToken.None);
        }
        catch (Exception)
        {
            await InvokeAsync(() =>
            {
                _timeZonesLoading = false;
                StateHasChanged();
            });
            return;
        }

        SetCachedTimeZones(built);

        await InvokeAsync(() =>
        {
            _timeZones.Clear();
            _timeZones.AddRange(built);
            _timeZonesLoading = false;
            StateHasChanged();
        });
    }

    private static List<(string Id, string Label)> BuildTimeZoneList()
    {
        var list = new List<(string Id, string Label)>();
        foreach (var tz in TimeZoneInfo.GetSystemTimeZones())
        {
            list.Add((tz.Id, $"{tz.DisplayName} ({tz.Id})"));
        }

        return list;
    }

    private static void SetCachedTimeZones(List<(string Id, string Label)> built)
    {
        lock (_timeZoneCacheLock)
        {
            _cachedTimeZones = built;
        }
    }

    private void UpdateDatePreview()
    {
        if (Model is null)
        {
            return;
        }
        _dateFormatError = null;
        try
        {
            _datePreview = DateTime.Now.ToString(Model.DateFormat, CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            _datePreview = "Invalid format";
            _dateFormatError = "Date format is not valid.";
        }
    }

    private void UpdateResolvedTimeZoneLabel()
    {
        _resolvedTimeZoneLabel = _timeZoneSelection == "Auto"
            ? _detectedTimeZoneLabel
            : _timeZoneSelection;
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

    private void OnDateFormatChanged(string value)
    {
        if (Model is null)
        {
            return;
        }
        Model.DateFormat = value;
        UpdateDatePreview();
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
        UpdateResolvedTimeZoneLabel();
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
        // Flip pinned theme: light to dark, dark to light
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
            _pinnedThemeBtnLabel = "Switch theme";
            _pinnedThemeBtnVariant = Variant.Outlined;
            _themeStatusText = "Following system preference";
        }
        else
        {
            _useSystemTheme = false;
            var pinned = Model.Theme == AppTheme.Dark ? "dark" : "light";
            var opposite = Model.Theme == AppTheme.Dark ? "light" : "dark";
            _pinnedThemeBtnLabel = $"{char.ToUpper(opposite[0], CultureInfo.InvariantCulture) + opposite[1..]} mode";
            _pinnedThemeBtnVariant = Variant.Filled;
            _themeStatusText = $"{char.ToUpper(pinned[0], CultureInfo.InvariantCulture) + pinned[1..]} theme, pinned";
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

    private async Task ShowHelpAsync()
    {
        await DialogService.ShowAsync<HelpDialog>(string.Empty, DialogDefaults.Wide);
    }

    protected override bool ValidateInputs()
    {
        _displayNameError = null;
        _dateFormatError = null;
        _dayStartError = null;

        if (Model is null)
        {
            return false;
        }

        Model.Normalize();

        if (!string.IsNullOrWhiteSpace(Model.DisplayName) && Model.DisplayName.Length > 40)
        {
            _displayNameError = "Display name must be 40 characters or fewer.";
        }

        try
        {
            _ = DateTime.Now.ToString(Model.DateFormat, CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            _dateFormatError = "Date format is not valid.";
        }

        return _displayNameError is null && _dateFormatError is null && _dayStartError is null;
    }

}
