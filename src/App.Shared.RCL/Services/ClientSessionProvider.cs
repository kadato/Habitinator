using System.Security.Claims;

using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Logging;

namespace App.Shared.RCL.Services;

public sealed class ClientSessionProvider : IClientSessionProvider, IDisposable
{
    private readonly AuthenticationStateProvider _auth;
    private readonly ILogger<ClientSessionProvider>? _logger;
    private readonly Lock _stateLock = new();
    private readonly TaskCompletionSource _ready =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private AuthenticationState? _lastState;
    private long _generation;
    private bool _disposed;

    public ClientSessionProvider(
        AuthenticationStateProvider auth,
        ILogger<ClientSessionProvider>? logger = null)
    {
        _auth = auth;
        _logger = logger;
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
        var generation = BeginUpdate();
        if (generation == 0)
        {
            _ready.TrySetResult();
            return;
        }

        try
        {
            var state = await _auth.GetAuthenticationStateAsync();
            if (TryApplyState(state, generation))
            {
                // Complete the readiness gate before notifying listeners. A listener
                // may await a settings read that waits on this task.
                _ready.TrySetResult();
                NotifyChanged();
            }
        }
        catch (Exception ex)
        {
            // Keep the previous state. The next change notification retries.
            _logger?.LogDebug(ex, "Reading the client authentication state failed.");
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
        var generation = BeginUpdate();
        if (generation == 0)
        {
            return;
        }

        try
        {
            var state = await task;
            if (TryApplyState(state, generation))
            {
                // Notify after the state is readable. Listeners read IsLoggedIn and
                // Email from this provider, so firing first made them see the old user.
                NotifyChanged();
            }
        }
        catch (Exception ex)
        {
            // Keep the previous state. The next change notification retries.
            _logger?.LogDebug(ex, "Observing the client authentication state change failed.");
        }
    }

    private long BeginUpdate()
    {
        lock (_stateLock)
        {
            return _disposed ? 0 : ++_generation;
        }
    }

    private bool TryApplyState(AuthenticationState state, long generation)
    {
        lock (_stateLock)
        {
            if (_disposed || generation != _generation)
            {
                return false;
            }

            _lastState = state;
            return true;
        }
    }

    private void NotifyChanged()
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            _disposed = true;
        }

        _auth.AuthenticationStateChanged -= OnAuthenticationStateChanged;
    }
}
