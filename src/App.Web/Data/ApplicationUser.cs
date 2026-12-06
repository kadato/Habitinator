using App.Shared.RCL.Models;

using Microsoft.AspNetCore.Identity;

namespace App.Web.Data;

public sealed class ApplicationUser : IdentityUser<Guid>
{
    public NotificationSettings? NotificationSettings { get; set; }

    /// <summary>Version of the notification settings document used for `If-Match` checks.</summary>
    public Guid NotificationSettingsVersion { get; set; }

    public UserPreferences? UserPreferences { get; set; }

    /// <summary>Version of the preferences document used for `If-Match` checks.</summary>
    public Guid UserPreferencesVersion { get; set; }
}
