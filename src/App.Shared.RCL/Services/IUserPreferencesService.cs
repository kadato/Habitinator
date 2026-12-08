using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services;

public interface IUserPreferencesService
{
    event EventHandler? Changed;

    Task<UserPreferences> GetAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(UserPreferences preferences, CancellationToken cancellationToken = default);
}

/// <summary>
///     Optional fast-path implemented by local-first preference services so boot and UI paths can
///     read cached preferences or defaults without blocking on the network.
/// </summary>
public interface IFastUserPreferencesService
{
    Task<UserPreferences> GetFastAsync(CancellationToken cancellationToken = default);
}

public static class UserPreferencesServiceExtensions
{
    /// <summary>
    ///     Returns locally cached preferences or defaults immediately when the service
    ///     supports a fast path. Falls back to
    ///     <see cref="IUserPreferencesService.GetAsync"/> otherwise.
    /// </summary>
    public static Task<UserPreferences> GetFastAsync(
        this IUserPreferencesService service,
        CancellationToken cancellationToken = default) =>
        service is IFastUserPreferencesService fast
            ? fast.GetFastAsync(cancellationToken)
            : service.GetAsync(cancellationToken);
}
