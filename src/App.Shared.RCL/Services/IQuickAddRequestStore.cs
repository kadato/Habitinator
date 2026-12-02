using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services;

/// <summary>
///     A one-shot request from a platform entry point, such as the home-screen widget, to open
///     the create editor. The board consumes the request after it loads and then clears it.
/// </summary>
public interface IQuickAddRequestStore
{
    /// <summary>Raised when a request arrives. The board listens so a tap works while it is already open.</summary>
    event EventHandler? Requested;

    void Request(BoardSection section);

    bool TryTake(out BoardSection section);
}
