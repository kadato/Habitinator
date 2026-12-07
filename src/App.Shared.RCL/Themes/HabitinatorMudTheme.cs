using MudBlazor;

namespace App.Shared.RCL.Themes;

/// <summary>
///     Dark and light palettes aligned with premium styling requirements.
/// </summary>
public static class HabitinatorMudTheme
{
    private const string White = "#ffffff";
    private const string Gray200 = "#e5e7eb";
    private const string NearBlack = "#030712";

    public static readonly MudTheme Default = new()
    {
        PaletteLight = new PaletteLight
        {
            Primary = "#2563eb",
            PrimaryContrastText = White,
            Secondary = "#475569",
            SecondaryContrastText = White,
            Error = "#b91c1c",
            ErrorContrastText = White,
            Info = "#0369a1",
            InfoContrastText = White,
            Success = "#15803d",
            SuccessContrastText = White,
            Warning = "#b45309",
            WarningContrastText = White,
            Tertiary = "#a78bfa",
            Black = "#0f172a",
            Background = "#f8fafc",
            BackgroundGray = "#f1f5f9",
            Surface = White,
            DrawerBackground = White,
            DrawerText = "#1e293b",
            AppbarBackground = White,
            AppbarText = "#1e293b",
            TextPrimary = "#0f172a",
            TextSecondary = "#475569",
            TextDisabled = "#94a3b8",
            ActionDefault = "#475569",
            Divider = "#e2e8f0",
            DividerLight = "#f1f5f9",
            TableLines = "#e2e8f0",
            LinesDefault = "#e2e8f0",
            Dark = "#0f172a",
            DarkContrastText = White
        },
        PaletteDark = new PaletteDark
        {
            Primary = "#2563eb",
            PrimaryContrastText = White,
            Secondary = "#94a3b8",
            SecondaryContrastText = "#f8fafc",
            Error = "#ffb4ab",
            ErrorContrastText = NearBlack,
            Info = "#7dd3fc",
            InfoContrastText = NearBlack,
            Success = "#86efac",
            SuccessContrastText = NearBlack,
            Warning = "#fcd34d",
            WarningContrastText = NearBlack,
            Tertiary = "#a78bfa",
            Black = NearBlack,
            Background = NearBlack,
            BackgroundGray = "#1f2937",
            Surface = "#111827",
            DrawerBackground = "#111827",
            DrawerText = Gray200,
            AppbarBackground = "#111827",
            AppbarText = Gray200,
            TextPrimary = Gray200,
            TextSecondary = "#9ca3af",
            TextDisabled = "#6b7280",
            ActionDefault = "#9ca3af",
            Divider = "#374151",
            DividerLight = "#1f2937",
            TableLines = "#374151",
            LinesDefault = "#374151",
            Dark = NearBlack,
            DarkContrastText = Gray200
        },
        LayoutProperties = new LayoutProperties
        {
            DefaultBorderRadius = "0.375rem"
        },
        Typography = HabitinatorTypography.Create()
    };
}
