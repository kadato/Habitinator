using System.Globalization;
using System.Resources;

namespace App.Shared.RCL.Localization;

/// <summary>
/// Reads user-facing text from the embedded resource files. Keys are the English
/// text, so a missing translation falls back to the source language. The tables
/// are grouped by area so a translator can work on one screen at a time.
/// </summary>
public static class Loc
{
    /// <summary>Text shared by more than one area, such as Save, Cancel, and generic errors.</summary>
    public static StringTable Common { get; } = new("Common");

    /// <summary>Landing page, sign in, registration, password reset, and privacy.</summary>
    public static StringTable Auth { get; } = new("Auth");

    /// <summary>Board, cards, columns, timer, sync status, command palette, and nav.</summary>
    public static StringTable Board { get; } = new("Board");

    /// <summary>Every dialog in <c>Components/Dialogs</c>.</summary>
    public static StringTable Dialogs { get; } = new("Dialogs");

    /// <summary>Settings sections, user preferences, notifications, MCP, and calendar feed.</summary>
    public static StringTable Settings { get; } = new("Settings");

    /// <summary>AI assistant drawer, composer, messages, and its settings section.</summary>
    public static StringTable Ai { get; } = new("Ai");

    /// <summary>Statistics, heatmaps, activity details, and the upcoming calendar.</summary>
    public static StringTable Stats { get; } = new("Stats");

    /// <summary>Text built in services: toasts, validation, reminders, and page titles.</summary>
    public static StringTable System { get; } = new("System");
}

/// <summary>One embedded resource file. An unknown key returns the key, which is the English text.</summary>
public sealed class StringTable
{
    private readonly ResourceManager _resources;

    internal StringTable(string name)
    {
        _resources = new ResourceManager($"App.Shared.RCL.Localization.{name}", typeof(StringTable).Assembly);
    }

    /// <summary>Gets the text for <paramref name="key"/> in the current UI culture.</summary>
    public string this[string key]
    {
        get
        {
            ArgumentNullException.ThrowIfNull(key);
            return _resources.GetString(key, CultureInfo.CurrentUICulture) ?? key;
        }
    }

    /// <summary>Gets a composite format string and fills in the arguments with the current culture.</summary>
    public string this[string key, params object?[] args]
    {
        get
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(args);
            return string.Format(CultureInfo.CurrentCulture, this[key], args);
        }
    }
}
