namespace App.Shared.RCL.Models;

/// <summary>
///     Urgency of a board item, shared by habits, dailies, and to-dos. <see cref="None" /> is the
///     default, so rows written before priorities existed read as unprioritized.
/// </summary>
public enum BoardPriority
{
    None = 0,
    Low = 1,
    Medium = 2,
    High = 3,
    Urgent = 4
}

/// <summary>Stored values, labels, and the rules that compare priorities.</summary>
public static class BoardPriorityRules
{
    /// <summary>A quick filter and the card badge call this level and above urgent work.</summary>
    public const BoardPriority HighThreshold = BoardPriority.High;

    public static IReadOnlyList<BoardPriority> All { get; } =
        [BoardPriority.None, BoardPriority.Low, BoardPriority.Medium, BoardPriority.High, BoardPriority.Urgent];

    /// <summary>Maps an out-of-range stored value to <see cref="BoardPriority.None" />.</summary>
    public static BoardPriority Normalize(BoardPriority value) =>
        Enum.IsDefined(value) ? value : BoardPriority.None;

    public static BoardPriority Normalize(int value) => Normalize((BoardPriority)value);

    /// <summary>The level and above are the "priority" quick filter.</summary>
    public static bool IsHigh(BoardPriority value) => Normalize(value) >= HighThreshold;

    public static string Label(BoardPriority value) => Normalize(value) switch
    {
        BoardPriority.Low => Loc.Common["Low"],
        BoardPriority.Medium => Loc.Common["Medium"],
        BoardPriority.High => Loc.Common["High"],
        BoardPriority.Urgent => Loc.Common["Urgent"],
        _ => Loc.Common["None"]
    };

    /// <summary>
    ///     Parses a level name for tools and quick add. Blank means <see cref="BoardPriority.None" />.
    ///     <c>!p1</c> is an expedited token that maps to <see cref="BoardPriority.Urgent" />.
    /// </summary>
    public static bool TryParse(string? text, out BoardPriority priority)
    {
        priority = BoardPriority.None;
        var value = text?.Trim();
        if (string.IsNullOrEmpty(value) || value.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (value.Equals("p1", StringComparison.OrdinalIgnoreCase))
        {
            priority = BoardPriority.Urgent;
            return true;
        }

        if (Enum.TryParse<BoardPriority>(value, ignoreCase: true, out var parsed)
            && Enum.IsDefined(parsed)
            && !char.IsDigit(value[0]))
        {
            priority = parsed;
            return true;
        }

        return false;
    }
}
