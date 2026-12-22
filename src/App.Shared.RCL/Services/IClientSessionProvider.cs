namespace App.Shared.RCL.Services;

public interface IClientSessionProvider
{
    bool IsLoggedIn { get; }
    bool IsLocalOnly => false;
    string? Email { get; }
    event EventHandler? Changed;

    /// <summary>
    ///     Completes after the provider has read the current session once. Callers
    ///     that need the user key before the first auth notification can await this.
    ///     Providers that are ready at construction return a completed task.
    /// </summary>
    Task WaitForReadyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
