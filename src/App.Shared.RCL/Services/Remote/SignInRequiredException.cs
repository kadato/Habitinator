namespace App.Shared.RCL.Services.Remote;

/// <summary>
///     The API rejected the request because there is no signed-in user. Callers use the type, not
///     the message, to tell an auth failure from an offline failure.
/// </summary>
public sealed class SignInRequiredException(string message) : InvalidOperationException(message)
{
}
