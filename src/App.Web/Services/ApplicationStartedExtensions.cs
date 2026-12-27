namespace App.Web.Services;

internal static class ApplicationStartedExtensions
{
    /// <summary>Waits for the host to start listening, or throws when shutdown starts first.</summary>
    public static async Task WaitForApplicationStartedAsync(
        this IHostApplicationLifetime lifetime,
        CancellationToken cancellationToken)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = lifetime.ApplicationStarted.Register(
            static state =>
            {
                ((TaskCompletionSource)state!).TrySetResult();
            },
            started);
        await started.Task.WaitAsync(cancellationToken);
    }
}
