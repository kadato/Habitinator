using App.Shared.RCL.Services.Board.Local;

namespace App.Shared.RCL.Services;

public static class InitialBoardLoadGateExtensions
{
    /// <summary>
    ///     Waits for the board's first read. The widget snapshot and the reminder plan then
    ///     read the warm cache instead of queueing a full board read ahead of first paint.
    ///     The timeout keeps them working when the board never mounts, for example on a deep link.
    /// </summary>
    public static async Task WaitForCompletionAsync(
        this BoardInitialLoadSignal gate,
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
