namespace App.Shared.RCL.Components;

/// <summary>
///     One card action. A single callback carries all of them so a board column does not
///     allocate a lambda per action for every card on every parent render.
/// </summary>
public enum BoardItemAction
{
    OpenEditor,
    Toggle,
    HabitUp,
    HabitDown,
    MoveUp,
    MoveDown,
    MoveToTop,
    MoveToBottom,
    Delete,
    Postpone,
    DelayTodo,
    SkipToday,
    StartFocus,
    ToggleSelection
}
