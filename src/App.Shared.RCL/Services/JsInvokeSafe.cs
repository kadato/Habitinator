using System.Diagnostics.CodeAnalysis;

using Microsoft.JSInterop;

namespace App.Shared.RCL.Services;

/// <summary>Invokes JS interop and swallows the exceptions that occur during navigation, disposal, or JS failure.</summary>
public static class JsInvokeSafe
{
    public static Task InvokeVoidAsync(IJSRuntime js, string identifier, params object?[]? args) =>
        InvokeVoidAsync(js, identifier, CancellationToken.None, args);

    public static async Task InvokeVoidAsync(
        IJSRuntime js,
        string identifier,
        CancellationToken cancellationToken,
        params object?[]? args)
    {
        try
        {
            await js.InvokeVoidAsync(identifier, cancellationToken, args);
        }
        catch (Exception ex) when (IsBenignJsFailure(ex))
        {
            // Ignored during page navigation, disposal, prerender, or unavailable scripts.
        }
    }

    public static Task<T?> InvokeAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)] T>(
        IJSRuntime js,
        string identifier,
        params object?[]? args) =>
        InvokeAsync<T>(js, identifier, CancellationToken.None, args);

    public static async Task<T?> InvokeAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)] T>(
        IJSRuntime js,
        string identifier,
        CancellationToken cancellationToken,
        params object?[]? args)
    {
        try
        {
            return await js.InvokeAsync<T>(identifier, cancellationToken, args);
        }
        catch (Exception ex) when (IsBenignJsFailure(ex))
        {
            return default;
        }
    }

    internal static bool IsBenignJsFailure(Exception ex) =>
        ex is JSDisconnectedException or JSException or OperationCanceledException or InvalidOperationException;
}
