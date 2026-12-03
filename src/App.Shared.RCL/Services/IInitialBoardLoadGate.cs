using App.Shared.RCL.Services.Board.Local;

namespace App.Shared.RCL.Services;

/// <summary>Signals when the home board has finished its first data load, used to defer non-critical startup work.</summary>
public interface IInitialBoardLoadGate
{
    bool IsComplete { get; }

    void MarkComplete();

    event EventHandler? Completed;
}

public sealed class InitialBoardLoadGate : IInitialBoardLoadGate
{
    private readonly BoardInitialLoadSignal? _signal;
    private bool _isComplete;

    public InitialBoardLoadGate()
    {
    }

    public InitialBoardLoadGate(BoardInitialLoadSignal signal)
    {
        _signal = signal;
    }

    public bool IsComplete => _isComplete;

    public event EventHandler? Completed;

    public void MarkComplete()
    {
        if (_isComplete)
        {
            return;
        }

        _isComplete = true;
        _signal?.MarkComplete();
        Completed?.Invoke(this, EventArgs.Empty);
    }
}

public static class InitialBoardLoadGateExtensions
{
    /// <summary>
    ///     Waits for the board's first read. The widget snapshot and the reminder plan then
    ///     read the warm cache instead of queueing a full board read ahead of first paint.
    ///     The timeout keeps them working when the board never mounts, for example on a deep link.
    /// </summary>
    public static async Task WaitForCompletionAsync(
        this IInitialBoardLoadGate gate,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (gate.IsComplete)
        {
            return;
        }

        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnCompleted(object? sender, EventArgs e) => completed.TrySetResult();

        gate.Completed += OnCompleted;
        try
        {
            if (gate.IsComplete)
            {
                return;
            }

            await completed.Task.WaitAsync(timeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            // The board did not mount. The caller still does its work.
        }
        finally
        {
            gate.Completed -= OnCompleted;
        }
    }
}
