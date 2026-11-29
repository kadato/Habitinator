using System.ComponentModel.DataAnnotations;

using Microsoft.Extensions.Validation;

namespace App.Shared.RCL.Models;

[ValidatableType]
public sealed record RegisterRequest(
    [Required, EmailAddress] string Email,
    [Required] string Password);

/// <summary>Outcome of <c>POST /api/auth/register</c> for MAUI and other API clients.</summary>
public sealed record RegistrationResult(bool Succeeded, IReadOnlyList<string>? ErrorDetails = null, string? OtherError = null)
{
    public string Message
    {
        get
        {
            if (Succeeded)
            {
                return string.Empty;
            }
            if (ErrorDetails is { Count: > 0 })
            {
                return string.Join(" ", ErrorDetails);
            }
            return OtherError ?? "Registration failed.";
        }
    }
}

[ValidatableType]
public sealed record LoginRequest(
    [Required, EmailAddress] string Email,
    [Required] string Password,
    bool RememberMe = false);

public sealed record LoginResponse(string AccessToken, string Email);

[ValidatableType]
public sealed record ForgotPasswordRequest(
    [Required, EmailAddress] string Email);

// MinLength(8) on a string reads Length, so the attribute's reflected Count path never runs.
#pragma warning disable IL2026
[ValidatableType]
public sealed record ResetPasswordRequest(
    [Required, EmailAddress] string Email,
    [Required] string Token,
    [Required, MinLength(8)] string NewPassword);

#pragma warning restore IL2026
[ValidatableType]
public sealed record DeleteAccountRequest(
    [Required] string Password);

[ValidatableType]
public sealed record CreateMcpTokenRequest(int? Days = 90, string? Label = null, string? Scope = "full");
public sealed record CreateMcpTokenResponse(
    string Token,
    DateTime ExpiresAtUtc,
    string Endpoint,
    int Days,
    Guid Id,
    string Label,
    string Scope = "full");

public sealed record McpTokenInfo(
    Guid Id,
    string Label,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc,
    DateTime? RevokedAtUtc,
    DateTime? LastUsedAtUtc = null,
    string Scope = "full");

