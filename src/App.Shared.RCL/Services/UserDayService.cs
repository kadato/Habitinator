using App.Shared.RCL.Models;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace App.Shared.RCL.Services;

public sealed class UserDayService(
    IClock clock,
    IUserTimeZoneService timeZone,
    IServiceProvider services,
    ILogger<UserDayService> logger) : IUserDayService, IDisposable
{
    private readonly SemaphoreSlim _initGate = new(1, 1);

    // Resolved on first use, not in the constructor. The preferences service reads the signed-in
    // user, and the MAUI session provider it depends on reaches back to the board store, so taking
    // preferences here would close a container cycle: board -> day -> preferences -> session -> board.
    private readonly Lazy<IUserPreferencesService> _preferences =
        new(() => services.GetRequiredService<IUserPreferencesService>());

    private TimeSpan _dayStartLocalTime;
    private DateOnly _lastSeenDay;
    private bool _initialized;
    private bool _disposed;

    public event EventHandler? DayChanged;

    public DateOnly Today => DailySchedule.LocalToday(clock, timeZone, _dayStartLocalTime);

    public TimeSpan DayStartLocalTime => _dayStartLocalTime;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized)
        {
            return;
        }

        await _initGate.WaitAsync(cancellationToken);
        try
        {
            if (_initialized)
            {
                return;
            }

            var tzTask = timeZone.InitializeAsync();
            var dayStartTask = LoadDayStartAsync(cancellationToken);
            await Task.WhenAll(tzTask, dayStartTask);
            _dayStartLocalTime = await dayStartTask;
            _initialized = true;
            _lastSeenDay = Today;
            _preferences.Value.Changed += OnPreferencesChanged;
        }
        finally
        {
            _initGate.Release();
        }
    }

    public void CheckForDayChange()
    {
        if (!_initialized)
        {
            return;
        }

        var today = Today;
        if (today == _lastSeenDay)
        {
            return;
        }

        _lastSeenDay = today;
        RaiseDayChanged();
    }

    private async Task<TimeSpan> LoadDayStartAsync(CancellationToken cancellationToken)
    {
        try
        {
            var prefs = await _preferences.Value.GetFastAsync(cancellationToken);
            return prefs.DayStartLocalTime;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not load the day-start preference. Using midnight.");
            return TimeSpan.Zero;
        }
    }

    private void OnPreferencesChanged(object? sender, EventArgs e)
    {
        _ = RefreshDayStartAsync();
    }

    private async Task RefreshDayStartAsync()
    {
        try
        {
            var dayStart = await LoadDayStartAsync(CancellationToken.None);
            var previousDay = _lastSeenDay;
            _dayStartLocalTime = dayStart;

            var today = Today;
            if (today == previousDay)
            {
                return;
            }

            _lastSeenDay = today;
            RaiseDayChanged();
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not refresh the effective local day after a preference change.");
        }
    }

    private void RaiseDayChanged()
    {
        var handlers = DayChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (var subscriber in handlers.GetInvocationList())
        {
            try
            {
                ((EventHandler)subscriber)(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "A day-change subscriber failed.");
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_initialized && _preferences.IsValueCreated)
        {
            _preferences.Value.Changed -= OnPreferencesChanged;
        }

        _initGate.Dispose();
    }
}
