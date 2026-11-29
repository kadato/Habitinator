namespace App.Shared.RCL.Services;

/// <summary>
///     Arguments for <c>HabitinatorModalSwipe.init</c>. Option names in a dictionary are
///     runtime data, so the trimmer cannot drop them as it can drop an anonymous type's getters.
/// </summary>
public static class ModalSwipeOptions
{
    /// <summary>A sheet that drags down to close and never drags sideways.</summary>
    public static Dictionary<string, object> DismissDown() => new(StringComparer.Ordinal)
    {
        ["horizontal"] = false,
        ["dismissDown"] = true
    };

    /// <summary>A sheet that drags sideways and does not close on a downward swipe.</summary>
    public static Dictionary<string, object> Horizontal() => new(StringComparer.Ordinal)
    {
        ["horizontal"] = true,
        ["dismissDown"] = false
    };
}
