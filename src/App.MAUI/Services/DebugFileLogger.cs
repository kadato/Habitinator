#if DEBUG
using System.Text;
using System.Threading.Channels;

using Microsoft.Extensions.Logging;

namespace App.MAUI.Services;

/// <summary>
///     Writes app and plugin log lines to a file in the app data directory for device checks. The
///     notification plugin reports a dropped reminder only through a logger hook, and the MAUI
///     Debug logger does not reach logcat, so a device run otherwise has no evidence. Debug builds
///     only; the file grows with normal use, so it is for diagnostics, not production.
/// </summary>
internal sealed class DebugFileLoggerProvider : ILoggerProvider
{
    private readonly DebugLogWriter _writer;

    public DebugFileLoggerProvider(string path)
    {
        _writer = new DebugLogWriter(path);
    }

    public ILogger CreateLogger(string categoryName) => new DebugFileLogger(_writer, categoryName);

    public void Dispose() => _writer.Dispose();
}

internal sealed class DebugFileLogger(DebugLogWriter writer, string category) : ILogger
{
    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    // When you debug on a device, you read this file, so skip the noisy categories. EF
    // command logs and HTTP retries stay at Warning.
    public bool IsEnabled(LogLevel logLevel) =>
        logLevel >= LogLevel.Information
        && !(logLevel < LogLevel.Warning
            && (category.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
                || category.StartsWith("System.Net.Http.HttpClient", StringComparison.Ordinal)
                || category == "Polly"));

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
        {
            return;
        }

        var line = $"{DateTimeOffset.Now:HH:mm:ss.fff} {logLevel} {category}: {formatter(state, exception)}";
        if (exception is not null)
        {
            line += Environment.NewLine + exception;
        }

        writer.Enqueue(line);
    }
}

/// <summary>
///     Appends log lines from one background task. The file opens once per session, so logging
///     stays off the caller's thread and does not reopen the file for every line.
/// </summary>
internal sealed class DebugLogWriter : IDisposable
{
    private const long MaxBytes = 4 * 1024 * 1024;

    private readonly Channel<string> _lines = Channel.CreateBounded<string>(new BoundedChannelOptions(4096)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true
    });

    private readonly Task _pump;

    public DebugLogWriter(string path)
    {
        _pump = Task.Run(() => PumpAsync(path));
    }

    public void Enqueue(string line) => _lines.Writer.TryWrite(line);

    private async Task PumpAsync(string path)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // A debug build would grow the file forever. Debugging on a device only needs the
            // recent sessions.
            if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
            {
                File.Delete(path);
            }

            await using var stream = new FileStream(
                path,
                FileMode.Append,
                FileAccess.Write,
                FileShare.ReadWrite,
                bufferSize: 4096,
                useAsync: true);
            await using var writer = new StreamWriter(stream);
            var batch = new StringBuilder();

            await foreach (var line in _lines.Reader.ReadAllAsync())
            {
                batch.AppendLine(line);
                while (_lines.Reader.TryRead(out var next))
                {
                    batch.AppendLine(next);
                }

                await writer.WriteAsync(batch.ToString());
                await writer.FlushAsync();
                batch.Clear();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Diagnostics must never break the notification path.
        }
    }

    public void Dispose()
    {
        _lines.Writer.TryComplete();
        try
        {
            _pump.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Shutdown is best effort.
        }
    }
}
#endif
