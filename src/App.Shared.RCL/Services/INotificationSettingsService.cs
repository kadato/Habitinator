using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services;

public interface INotificationSettingsService
{
    event EventHandler? Changed;

    Task<NotificationSettings> GetAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(NotificationSettings settings, CancellationToken cancellationToken = default);
}

/// <summary>
///     Optional fast-path implemented by local-first notification settings services so boot
///     hosts can read cached settings or defaults without blocking on the network.
/// </summary>
public interface IFastNotificationSettingsService
{
    Task<NotificationSettings> GetFastAsync(CancellationToken cancellationToken = default);
}

public static class NotificationSettingsServiceExtensions
{
    public static Task<NotificationSettings> GetFastAsync(
        this INotificationSettingsService service,
        CancellationToken cancellationToken = default) =>
        service is IFastNotificationSettingsService fast
            ? fast.GetFastAsync(cancellationToken)
            : service.GetAsync(cancellationToken);
}
