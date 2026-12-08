using App.Shared.RCL.Models;

using Microsoft.Extensions.Logging;

namespace App.Shared.RCL.Services.Remote;

public sealed class RemoteNotificationSettingsService : LocalFirstSettingsServiceBase<NotificationSettings>, INotificationSettingsService, IFastNotificationSettingsService
{
    private const string PreferencesKey = "notification_settings_v1";

    public RemoteNotificationSettingsService(
        IHttpClientFactory http,
        IClientSessionProvider sessionProvider,
        ILocalSettingsStore localStore,
        ILogger<RemoteNotificationSettingsService> logger)
        : base(
            http,
            sessionProvider,
            localStore,
            logger,
            new LocalFirstSettingsOptions<NotificationSettings>(
                PreferencesKey,
                "api/settings/notifications",
                NotificationSettingsJson.DeserializeOrDefault,
                NotificationSettingsJson.Serialize,
                SharedJson.Info<NotificationSettings>()))
    {
    }
}

