using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;

namespace App.Web.Services;

public interface IEmailSender
{
    Task SendPasswordResetAsync(string email, string resetLink, CancellationToken cancellationToken = default);
}

public sealed class LoggingEmailSender(
    ILogger<LoggingEmailSender> logger,
    IWebHostEnvironment environment) : IEmailSender
{
    public Task SendPasswordResetAsync(string email, string resetLink, CancellationToken cancellationToken = default)
    {
        if (environment.IsDevelopment())
        {
            // The link is the only way to finish a reset without SMTP in local development.
            logger.LogInformation(
                "Password reset requested for {Email}. Development reset link: {ResetLink}",
                email,
                resetLink);
            return Task.CompletedTask;
        }

        // Never write a live reset token to production logs. Application Insights ingests
        // Information-level logs, and a reset link grants full account access.
        logger.LogWarning(
            "Password reset requested for {Email}, but SMTP is not configured. The email was not sent.",
            email);
        return Task.CompletedTask;
    }
}
