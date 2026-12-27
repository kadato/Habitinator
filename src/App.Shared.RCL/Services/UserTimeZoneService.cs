using Microsoft.JSInterop;

namespace App.Shared.RCL.Services;

public sealed class UserTimeZoneService(IJSRuntime jsRuntime, IClock clock) : IUserTimeZoneService
{
    private readonly IJSRuntime _jsRuntime = jsRuntime;
    private readonly IClock _clock = clock;
    private string? _timeZoneId;
    private string? _overrideTimeZoneId;
    private int _utcOffsetMinutes;
    private TimeZoneInfo? _timeZoneInfo;
    private string? _detectedTimeZoneId;
    private int _detectedUtcOffsetMinutes;
    private TimeZoneInfo? _detectedTimeZoneInfo;
    private bool _browserDetected;

    public string? TimeZoneId => _timeZoneId;
    public bool IsDetected => _browserDetected && _timeZoneInfo is not null;

    public void SetOverride(string? timeZoneId)
    {
        _overrideTimeZoneId = string.IsNullOrWhiteSpace(timeZoneId) ? null : timeZoneId;
        if (!_browserDetected && _timeZoneInfo is null)
        {
            return;
        }

        ApplyOverrideIfNeeded();
    }

    public DateOnly LocalToday => GetLocalDate(_clock.UtcNow);

    public DateTimeOffset ConvertToLocal(DateTimeOffset utcTime)
    {
        EnsureInitialized();

        if (_timeZoneInfo is null)
        {
            // Fallback: use the offset we detected from JS
            return utcTime.AddMinutes(-_utcOffsetMinutes);
        }

        try
        {
            return TimeZoneInfo.ConvertTime(utcTime, _timeZoneInfo);
        }
        catch (InvalidTimeZoneException)
        {
            // Fallback if conversion fails
            return utcTime.AddMinutes(-_utcOffsetMinutes);
        }
    }

    public DateTimeOffset ConvertToUtc(DateTimeOffset localTime)
    {
        EnsureInitialized();

        if (_timeZoneInfo is null)
        {
            return localTime.AddMinutes(_utcOffsetMinutes);
        }

        try
        {
            // Convert from local to UTC
            var unspecified = DateTime.SpecifyKind(localTime.DateTime, DateTimeKind.Unspecified);
            return TimeZoneInfo.ConvertTimeToUtc(unspecified, _timeZoneInfo);
        }
        catch (InvalidTimeZoneException)
        {
            return localTime.AddMinutes(_utcOffsetMinutes);
        }
    }

    public TimeSpan ConvertLocalTimeToUtc(TimeSpan localTime)
    {
        EnsureInitialized();

        // Create a datetime with the local time today in the user's timezone
        var localToday = LocalToday;
        var timeOnly = TimeOnly.FromTimeSpan(localTime);
        var localDateTime = localToday.ToDateTime(timeOnly);
        var localDto = new DateTimeOffset(localDateTime, TimeSpan.FromMinutes(-_utcOffsetMinutes));

        var utcDto = ConvertToUtc(localDto);
        return utcDto.TimeOfDay;
    }

    public TimeSpan ConvertUtcTimeToLocal(TimeSpan utcTime)
    {
        EnsureInitialized();

        // Create a datetime with the UTC time today
        var utcToday = DateOnly.FromDateTime(_clock.UtcNow.UtcDateTime);
        var timeOnly = TimeOnly.FromTimeSpan(utcTime);
        var utcDateTime = utcToday.ToDateTime(timeOnly);
        var utcDto = new DateTimeOffset(utcDateTime, TimeSpan.Zero);

        var localDto = ConvertToLocal(utcDto);
        return localDto.TimeOfDay;
    }

    private DateOnly GetLocalDate(DateTimeOffset utcNow)
    {
        var local = ConvertToLocal(utcNow);
        return DateOnly.FromDateTime(local.DateTime);
    }

    private void EnsureInitialized()
    {
        if (_browserDetected || _timeZoneInfo is not null)
        {
            return;
        }

        // Synchronous initialization is not possible with JS interop
        // The InitializeAsync method should be called first
        // This is a fallback that uses system local time
        try
        {
            _timeZoneInfo = TimeZoneInfo.Local;
            _utcOffsetMinutes = (int)_timeZoneInfo.BaseUtcOffset.TotalMinutes;
            _timeZoneId = _timeZoneInfo.Id;
        }
        catch (TimeZoneNotFoundException)
        {
            _utcOffsetMinutes = 0;
        }

        _detectedTimeZoneInfo = _timeZoneInfo;
        _detectedTimeZoneId = _timeZoneId;
        _detectedUtcOffsetMinutes = _utcOffsetMinutes;
        ApplyOverrideIfNeeded();
    }

    /// <summary>
    ///     Initialize the timezone from the browser/device.
    ///     Should be called once at app startup.
    /// </summary>
    public async Task InitializeAsync()
    {
        if (_browserDetected)
        {
            return;
        }

        try
        {
            string? timeZoneId;
            int offsetMinutes;
            if (_jsRuntime is IJSInProcessRuntime sync && TryReadInlineTimezone(sync, out timeZoneId, out offsetMinutes))
            {
                // Read synchronously from the inline head script to avoid an async script load waterfall.
            }
            else
            {
                await _jsRuntime.InvokeVoidAsync("habitinatorLoadScript", "_content/App.Shared.RCL/js/userTimezone.js");

                // Get the timezone ID from the browser.
                timeZoneId = await _jsRuntime.InvokeAsync<string?>("habitinatorGetUserTimezone");

                // Get the offset in minutes. Negative for East of UTC, positive for West.
                offsetMinutes = await _jsRuntime.InvokeAsync<int>("habitinatorGetTimezoneOffsetMinutes");
            }
            _utcOffsetMinutes = offsetMinutes;

            if (!string.IsNullOrWhiteSpace(timeZoneId))
            {
                _timeZoneId = timeZoneId;

                // Try to find the timezone on the server
                try
                {
                    _timeZoneInfo = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
                }
                catch (TimeZoneNotFoundException)
                {
                    // Timezone not found on this system - create a custom one from offset
                    // This handles cases like "Europe/Budapest" on Windows which uses different IDs
                    var offset = TimeSpan.FromMinutes(-offsetMinutes); // offsetMinutes is negative for East
                    _timeZoneInfo = TimeZoneInfo.CreateCustomTimeZone(
                        timeZoneId,
                        offset,
                        timeZoneId,
                        timeZoneId);
                }
            }
            else
            {
                // Fallback to system local timezone
                _timeZoneInfo = TimeZoneInfo.Local;
                _timeZoneId = _timeZoneInfo.Id;
            }
        }
        catch (JSDisconnectedException)
        {
            // JS runtime not available, e.g. during prerendering
            _timeZoneInfo = TimeZoneInfo.Local;
            _timeZoneId = _timeZoneInfo?.Id;
        }
        catch (Exception)
        {
            // Any other error, use system local
            _timeZoneInfo = TimeZoneInfo.Local;
            _timeZoneId = _timeZoneInfo?.Id;
        }

        _detectedTimeZoneInfo = _timeZoneInfo;
        _detectedTimeZoneId = _timeZoneId;
        _detectedUtcOffsetMinutes = _utcOffsetMinutes;
        _browserDetected = true;
        ApplyOverrideIfNeeded();
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "String and int JS interop return values are primitives and trim-safe.")]
    private static bool TryReadInlineTimezone(IJSInProcessRuntime sync, out string? timeZoneId, out int offsetMinutes)
    {
        try
        {
            offsetMinutes = sync.Invoke<int>("habitinatorGetTimezoneOffsetMinutes");
            timeZoneId = sync.Invoke<string?>("habitinatorGetUserTimezone");
            return true;
        }
        catch
        {
            timeZoneId = null;
            offsetMinutes = 0;
            return false;
        }
    }

    private void ApplyOverrideIfNeeded()
    {
        if (!string.IsNullOrWhiteSpace(_overrideTimeZoneId))
        {
            try
            {
                var overridden = TimeZoneInfo.FindSystemTimeZoneById(_overrideTimeZoneId);
                _timeZoneInfo = overridden;
                _timeZoneId = _overrideTimeZoneId;
                _utcOffsetMinutes = (int)overridden.BaseUtcOffset.TotalMinutes;
                return;
            }
            catch (TimeZoneNotFoundException)
            {
                // Invalid override: fall back to the detected timezone.
            }
            catch (InvalidTimeZoneException)
            {
                // Invalid override: fall back to the detected timezone.
            }
        }

        _timeZoneInfo = _detectedTimeZoneInfo;
        _timeZoneId = _detectedTimeZoneId;
        _utcOffsetMinutes = _detectedUtcOffsetMinutes;
    }

    /// <summary>
    ///     Gets the timezone abbreviation for display purposes, e.g. "EST" or "UTC+2".
    /// </summary>
    public string GetTimeZoneAbbreviation()
    {
        if (!IsDetected)
        {
            return "UTC";
        }

        var offset = TimeSpan.FromMinutes(-_utcOffsetMinutes);
        var sign = offset >= TimeSpan.Zero ? "+" : "-";
        var hours = Math.Abs(offset.Hours);
        var minutes = Math.Abs(offset.Minutes);

        if (minutes == 0)
        {
            return $"UTC{sign}{hours}";
        }

        return $"UTC{sign}{hours}:{minutes:D2}";
    }
}
