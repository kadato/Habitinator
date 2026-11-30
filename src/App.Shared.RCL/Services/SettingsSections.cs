namespace App.Shared.RCL.Services;

/// <summary>
///     Indexes of the settings tabs. The switcher, both hosts, the palette, and the AI drawer
///     read the same constants so a new tab cannot leave one entry point pointing at the wrong
///     section.
/// </summary>
public static class SettingsSections
{
    public const int General = 0;
    public const int Timer = 1;
    public const int Notifications = 2;
    public const int Account = 3;
    public const int AiAssistant = 4;
    public const int Integrations = 5;
}
