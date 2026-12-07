using Android.Content;

using AndroidX.Work;

using App.Shared.RCL.Services.Board.Local;

using Microsoft.Extensions.DependencyInjection;

namespace App.MAUI;

/// <summary>
///     Periodic Android background drain. WorkManager starts the process when needed, so the
///     MAUI service container is available by the time the worker runs. The pass respects the
///     pause preference and the coordinator lease, and it is short enough for a background slot.
/// </summary>
public sealed class BoardSyncWorker(Context context, WorkerParameters workerParameters)
    : Worker(context, workerParameters)
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(30);

    public override Result DoWork()
    {
        try
        {
            if (IPlatformApplication.Current?.Services is not IServiceProvider services
                || services.GetService(typeof(BoardSyncCoordinator)) is not BoardSyncCoordinator sync)
            {
                // The process started for the worker before the MAUI container was ready.
                // Ask WorkManager to try again with its normal backoff.
                return Result.InvokeRetry()!;
            }

            using var cts = new CancellationTokenSource(Budget);
            sync.RunPullAndDrainAsync(
                    notifyOnProgress: false,
                    cts.Token,
                    allowWhileHidden: true)
                .GetAwaiter()
                .GetResult();
            return Result.InvokeSuccess()!;
        }
        catch (OperationCanceledException)
        {
            return Result.InvokeRetry()!;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return Result.InvokeRetry()!;
        }
    }
}

internal static class BoardSyncWorkScheduler
{
    private const string WorkName = "habitinator-board-sync";

    public static void Schedule(Context context)
    {
        try
        {
            var constraints = new Constraints.Builder()
                .SetRequiredNetworkType(NetworkType.Connected!)
                .Build();
            var request = new PeriodicWorkRequest.Builder(typeof(BoardSyncWorker), 15, Java.Util.Concurrent.TimeUnit.Minutes!)
                .SetConstraints(constraints)
                .Build();

            WorkManager.GetInstance(context).EnqueueUniquePeriodicWork(
                WorkName,
                ExistingPeriodicWorkPolicy.Keep!,
                request);
        }
        catch (Exception ex)
        {
            // Background sync is best effort. The app still syncs on resume and reconnect.
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }
}
