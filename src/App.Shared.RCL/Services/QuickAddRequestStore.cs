using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services;

/// <summary>
///     Holds the newest quick-add request. It is a singleton because the platform entry point and
///     the board component can live in different DI scopes. The newest request wins.
/// </summary>
public sealed class QuickAddRequestStore : IQuickAddRequestStore
{
    private readonly Lock _gate = new();
    private BoardSection? _pending;

    public event EventHandler? Requested;

    public void Request(BoardSection section)
    {
        lock (_gate)
        {
            _pending = section;
        }

        Requested?.Invoke(this, EventArgs.Empty);
    }

    public bool TryTake(out BoardSection section)
    {
        lock (_gate)
        {
            if (_pending is { } pending)
            {
                _pending = null;
                section = pending;
                return true;
            }
        }

        section = default;
        return false;
    }
}
