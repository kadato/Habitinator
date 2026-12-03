using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.WebUtilities;

namespace App.Shared.RCL.Services;

/// <summary>Maps auth-page redirect query strings to user-facing messages, shared by the web and MAUI hosts.</summary>
public static class AuthQueryMessages
{
    public static string? Resolve(NavigationManager navigation)
    {
        var query = QueryHelpers.ParseQuery(navigation.ToAbsoluteUri(navigation.Uri).Query);
        if (query.TryGetValue("registered", out var registered) && registered == "1")
        {
            return Loc.Auth["Registration complete. You can sign in now."];
        }

        if (query.TryGetValue("reset", out var reset) && reset == "1")
        {
            return Loc.Auth["Password has been reset. Sign in with your new password."];
        }

        if (query.TryGetValue("error", out var error) && error == "1")
        {
            return Loc.Auth["Invalid email or password."];
        }

        if (query.TryGetValue("guest", out var guest) && guest == "missing")
        {
            return Loc.Auth["Demo guest is not available."];
        }

        if (query.TryGetValue("guest", out guest) && guest == "offline")
        {
            return Loc.Auth["Can't reach the demo server. Check your connection and try again."];
        }

        return null;
    }

    public static AuthRegisterQuery ResolveRegister(NavigationManager navigation)
    {
        var query = QueryHelpers.ParseQuery(navigation.ToAbsoluteUri(navigation.Uri).Query);
        var email = query.TryGetValue("email", out var emailValue) && !string.IsNullOrWhiteSpace(emailValue)
            ? emailValue.ToString()
            : null;
        var message = query.TryGetValue("error", out var error) && error == "1"
            ? Loc.Auth["Registration failed. Try a longer password or another email."]
            : null;

        return new AuthRegisterQuery(email, message);
    }
}

public sealed record AuthRegisterQuery(string? Email, string? Message);
