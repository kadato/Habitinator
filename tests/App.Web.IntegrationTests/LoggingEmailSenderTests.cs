using App.Web.Services;

using FluentAssertions;

using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using NSubstitute;

namespace App.Web.IntegrationTests;

public sealed class LoggingEmailSenderTests
{
    private const string ResetLink = "https://example.test/auth/reset-password?email=user%40example.com&token=secret-token";

    [Fact]
    public async Task Development_LogsTheResetLink()
    {
        var logger = new RecordingLogger<LoggingEmailSender>();
        var sender = new LoggingEmailSender(logger, CreateEnvironment(Environments.Development));

        await sender.SendPasswordResetAsync("user@example.com", ResetLink);

        logger.Messages.Should().ContainSingle(message => message.Contains("secret-token", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Production_DoesNotLogTheResetLink()
    {
        var logger = new RecordingLogger<LoggingEmailSender>();
        var sender = new LoggingEmailSender(logger, CreateEnvironment(Environments.Production));

        await sender.SendPasswordResetAsync("user@example.com", ResetLink);

        logger.Messages.Should().NotContain(message => message.Contains("secret-token", StringComparison.Ordinal));
        logger.Messages.Should().ContainSingle(message => message.Contains("SMTP is not configured", StringComparison.Ordinal));
    }

    private static IWebHostEnvironment CreateEnvironment(string environmentName)
    {
        var environment = Substitute.For<IWebHostEnvironment>();
        environment.EnvironmentName.Returns(environmentName);
        return environment;
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        private readonly List<string> _messages = [];

        public IReadOnlyList<string> Messages => _messages;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            _messages.Add(formatter(state, exception));
    }
}
