namespace App.Shared.RCL.Models;

public enum EditDialogAction
{
    Close,
    Archive,
    Delete
}

public record EditDailyDialogResult(EditDialogAction Action);

#pragma warning disable S107, S1172, CA1801 // Compatibility constructors keep existing dialog call sites compiling.
public record EditHabitDialogResult(EditDialogAction Action)
{
    public EditHabitDialogResult(
        EditDialogAction action,
        string title,
        string? notes,
        string? tags,
        bool trackPlus,
        bool trackMinus,
        HabitResetPeriod resetPeriod,
        int counter,
        int negativeCounter,
        string? checklistJson,
        int? targetCount = null,
        int weekdays = 0) : this(action)
    {
        _ = (title, notes, tags, trackPlus, trackMinus, resetPeriod, counter, negativeCounter, checklistJson, targetCount, weekdays);
    }
}

public record EditTodoDialogResult(EditDialogAction Action)
{
    public EditTodoDialogResult(
        EditDialogAction action,
        string title,
        string? notes,
        string? tags,
        string? checklistJson,
        DateOnly? dueDate,
        TodoRepeatType repeat = TodoRepeatType.None,
        int repeatInterval = 1,
        DateOnly? repeatEndDate = null) : this(action)
    {
        _ = (title, notes, tags, checklistJson, dueDate, repeat, repeatInterval, repeatEndDate);
    }
}
#pragma warning restore S107, S1172, CA1801
