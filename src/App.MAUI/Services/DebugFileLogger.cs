#if DEBUG
using Microsoft.Extensions.Logging;

namespace App.MAUI.Services;

/// <summary>
///     Writes app and plugin log lines to a file in the app data directory for device checks. The
///     notification plugin reports a dropped reminder only through a logger hook, and the MAUI
///     Debug logger does not reach logcat, so a device run otherwise has no evidence. Debug builds
///     only; the file grows with normal use, so it is for diagnostics, not production.
/// </summary>
internal sealed class DebugFileLoggerProvider(string path) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new DebugFileLogger(path, categoryName);

    public void Dispose()
    {
    }
}

internal sealed class DebugFileLogger(string path, string category) : ILogger
{
    private readonly Lock _gate = new();

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        var line = $"{DateTimeOffset.Now:HH:mm:ss.fff} {logLevel} {category}: {formatter(state, exception)}";
        if (exception is not null)
        {
            line += Environment.NewLine + exception;
        }

        lock (_gate)
        {
            try
            {
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch (IOException)
            {
                // Diagnostics must never break the notification path.
            }
            catch (UnauthorizedAccessException)
            {
                // Diagnostics must never break the notification path.
            }
        }
    }
}
#endif
