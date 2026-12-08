namespace App.Shared.RCL.Services.CommandPalette;

/// <summary>Canonical category keys and localized display labels for command palette items.</summary>
public static class CommandPaletteCategories
{
    public const string Suggested = "Suggested";
    public const string Actions = "Actions";
    public const string DeleteItems = "Delete Items";
    public const string Recent = "Recent";
    public const string QuickAdd = "Quick add";
    public const string Navigation = "Navigation";
    public const string Appearance = "Appearance";
    public const string Help = "Help";
    public const string AiAssistant = "AI assistant";
    public const string Timer = "Timer";
    public const string Duration = "Duration";
    public const string Mode = "Mode";
    public const string Target = "Target";
    public const string SessionTarget = "Session target";
    public const string Habits = "Habits";
    public const string Dailies = "Dailies";
    public const string Todos = "To-dos";

    public static string GetLabel(string category) => category switch
    {
        Suggested => Loc.Board["Suggested"],
        Actions => Loc.Board["Actions"],
        DeleteItems => Loc.Board["Delete Items"],
        Recent => Loc.Board["Recent"],
        QuickAdd => Loc.Board["Quick add"],
        Navigation => Loc.Board["Navigation"],
        Appearance => Loc.Board["Appearance"],
        Help => Loc.Board["Help"],
        AiAssistant => Loc.Board["AI assistant"],
        Timer => Loc.Board["Timer"],
        Duration => Loc.Board["Duration"],
        Mode => Loc.Board["Mode"],
        Target => Loc.Board["Target"],
        SessionTarget => Loc.Board["Session target"],
        Habits => Loc.Board["Habits"],
        Dailies => Loc.Board["Dailies"],
        Todos => Loc.Board["To-dos"],
        _ => category
    };
}
