using System.Globalization;

using App.Shared.RCL.Models;

using Microsoft.Extensions.Logging;

namespace App.Shared.RCL.Services;

public sealed class UserDateFormatService : IUserDateFormatService, IDisposable
{
    private readonly IUserPreferencesService _preferencesService;
    private readonly ILogger<UserDateFormatService> _logger;
    private string _dateFormat = UserPreferences.DefaultDateFormat;
    private bool _initialized;
    private readonly Lock _dateCacheLock = new();
    private readonly Dictionary<DateOnly, string> _dateCache = [];
    private string? _cachedFormatKey;
    private string? _cachedCultureName;

    public UserDateFormatService(IUserPreferencesService preferencesService, ILogger<UserDateFormatService> logger)
    {
        _preferencesService = preferencesService;
        _logger = logger;
        _preferencesService.Changed += OnPreferencesChanged;
    }

    public string DateFormat => _dateFormat;

    public void ApplyFromPreferences(UserPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        _dateFormat = NormalizeFormat(preferences.DateFormat);
        _initialized = true;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized)
        {
            return;
        }

        var prefs = await _preferencesService.GetFastAsync(cancellationToken);
        ApplyFromPreferences(prefs);
    }

    public string Format(DateOnly dateValue)
    {
        var format = EffectiveFormat;
        var culture = CultureInfo.CurrentCulture;
        var cultureName = culture.Name;
        lock (_dateCacheLock)
        {
            if (!string.Equals(_cachedFormatKey, format, StringComparison.Ordinal)
                || !string.Equals(_cachedCultureName, cultureName, StringComparison.Ordinal))
            {
                _dateCache.Clear();
                _cachedFormatKey = format;
                _cachedCultureName = cultureName;
            }
            else if (_dateCache.TryGetValue(dateValue, out var cached))
            {
                return cached;
            }

            var formatted = dateValue.ToString(format, culture);
            if (_dateCache.Count < 2048)
            {
                _dateCache[dateValue] = formatted;
            }

            return formatted;
        }
    }

    public string Format(DateTime dateTime)
    {
        return dateTime.ToString($"{EffectiveFormat} HH:mm", CultureInfo.CurrentCulture);
    }

    private string EffectiveFormat => _initialized ? _dateFormat : UserPreferences.DefaultDateFormat;

    private void OnPreferencesChanged(object? sender, EventArgs e)
    {
        _ = RefreshFormatAsync();
    }

    private async Task RefreshFormatAsync()
    {
        try
        {
            var prefs = await _preferencesService.GetFastAsync();
            _dateFormat = NormalizeFormat(prefs.DateFormat);
            _initialized = true;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to refresh date format from preferences; using default.");
            _dateFormat = UserPreferences.DefaultDateFormat;
        }
    }

    private static string NormalizeFormat(string? format)
    {
        if (string.IsNullOrWhiteSpace(format))
        {
            return UserPreferences.DefaultDateFormat;
        }

        try
        {
            // Validate against DateOnly so time specifiers and DateTime-only
            // formats fall back instead of throwing when Format(DateOnly) runs.
            _ = new DateOnly(1970, 1, 1).ToString(format, CultureInfo.InvariantCulture);
            return format;
        }
        catch (FormatException)
        {
            return UserPreferences.DefaultDateFormat;
        }
    }

    public void Dispose()
    {
        _preferencesService.Changed -= OnPreferencesChanged;
    }
}
