using System.Security.Claims;

using Microsoft.AspNetCore.Components.Authorization;

namespace App.Shared.RCL.Services;

public sealed class ClientSessionProvider : IClientSessionProvider, IDisposable
{
    private readonly AuthenticationStateProvider _auth;
    private readonly TaskCompletionSource _ready =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private AuthenticationState? _lastState;

    public ClientSessionProvider(AuthenticationStateProvider auth)
    {
        _auth = auth;
        _auth.AuthenticationStateChanged += OnAuthenticationStateChanged;
        _ = RefreshAsync();
    }

    public bool IsLoggedIn => _lastState?.User.Identity?.IsAuthenticated == true;

    public bool IsLocalOnly => LocalOnlyMode.IsLocalOnlyEmail(Email);

    public string? Email
    {
        get
        {
            if (_lastState is not { } state)
            {
                return null;
            }

            var user = state.User;
            return user.FindFirst(ClaimTypes.Email)?.Value ?? user.Identity?.Name;
        }
    }

    public event EventHandler? Changed;

    public Task WaitForReadyAsync(CancellationToken cancellationToken = default) =>
        _ready.Task.WaitAsync(cancellationToken);

    private async Task RefreshAsync()
    {
        try
        {
            _lastState = await _auth.GetAuthenticationStateAsync();
            // Complete the readiness gate before notifying listeners. A listener
            // may await a settings read that waits on this task.
            _ready.TrySetResult();
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            // Keep the previous state. The next change notification retries.
        }
        finally
        {
            // Let settings reads continue even when the auth read failed. They
            // fall back to the anonymous key instead of blocking the client.
            _ready.TrySetResult();
        }
    }

    private void OnAuthenticationStateChanged(Task<AuthenticationState> task)
    {
        _ = ObserveStateAsync(task);
    }

    private async Task ObserveStateAsync(Task<AuthenticationState> task)
    {
        try
        {
            _lastState = await task;
            // Notify after the state is readable. Listeners read IsLoggedIn and
            // Email from this provider, so firing first made them see the old user.
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            // Keep the previous state. The next change notification retries.
        }
    }

    public void Dispose()
    {
        _auth.AuthenticationStateChanged -= OnAuthenticationStateChanged;
    }
}
