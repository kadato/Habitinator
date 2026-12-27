#pragma warning disable CA1724 // Type name 'App' conflicts with namespace 'App' - MAUI framework requires this naming convention

using App.MAUI.Services;
using App.Shared.RCL.Services.Board.Local;

using Microsoft.Extensions.Logging;

namespace App.MAUI;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var window = new Window(new MainPage()) { Title = "Habitinator" };
        window.Stopped += OnWindowStopped;
        window.Resumed += OnWindowResumed;
        return window;
    }

    private static IServiceProvider? Services => IPlatformApplication.Current?.Services;

    private static T? GetService<T>() where T : class => Services?.GetService<T>();

    private static void OnWindowStopped(object? sender, EventArgs e) => _ = DrainBeforeStoppingAsync();

    /// <summary>
    ///     Runs one last best-effort sync when the window is backgrounded. The OS may
    ///     suspend the process soon after, so the pass is short and respects the pause
    ///     preference. It is not a replacement for a native background worker.
    /// </summary>
    private static async Task DrainBeforeStoppingAsync()
    {
        var sp = Services;
        if (sp is null)
        {
            return;
        }

        var logger = sp.GetService<ILoggerFactory>()?.CreateLogger("App");
        try
        {
            if (sp.GetService<ApiSession>() is not { IsLocalOnly: true }
                && sp.GetService<BoardSyncCoordinator>() is BoardSyncCoordinator sync)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await sync.RunPullAndDrainAsync(notifyOnProgress: false, cts.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // The OS suspended the app or the short budget ran out.
        }
        catch (Exception ex)
        {
            logger?.LogDebug(ex, "Final sync before backgrounding failed.");
        }
        finally
        {
            SetSyncActive(false);
            if (sp.GetService<MauiBoardHubService>() is MauiBoardHubService hub)
            {
                try
                {
                    await hub.DisconnectAsync(CancellationToken.None);
                }
                catch (Exception ex)
                {
                    logger?.LogDebug(ex, "Disconnecting SignalR before backgrounding failed.");
                }
            }
        }
    }

    private static void OnWindowResumed(object? sender, EventArgs e) => SetSyncActive(true);

    protected override void OnStart()
    {
        base.OnStart();
        RequestLocalStoreReady();
        RequestDailyReminderReschedule();
        RequestTodayDailiesWidgetRefresh();
        Connectivity.ConnectivityChanged += OnConnectivityChanged;
    }

    private static void RequestLocalStoreReady()
    {
        if (GetService<IBoardLocalStoreLifecycle>() is { } store)
        {
            _ = RunStartupTaskAsync("SQLite store init", store.EnsureStoreReadyAsync);
        }
    }

    protected override void OnResume()
    {
        base.OnResume();
        SetSyncActive(true);
        // Re-subscribe after any sleep cycle. ConnectivityChanged is process-wide
        // and must stay wired for offline and online transitions.
        try
        {
            Connectivity.ConnectivityChanged -= OnConnectivityChanged;
        }
        catch
        {
            // Best effort. Subscribe below either way.
        }

        try
        {
            Connectivity.ConnectivityChanged += OnConnectivityChanged;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex.Message);
        }

        RequestDailyReminderReschedule();
        RequestTodayDailiesWidgetRefresh();
        RequestHubAndSync();
    }

    private static void RequestHubAndSync()
    {
        if (GetService<ApiSession>() is { IsLocalOnly: true })
        {
            return;
        }

        if (GetService<MauiBoardHubService>() is { } hub)
        {
            _ = RunStartupTaskAsync("hub reconnect", hub.EnsureConnectedAsync);
        }

        if (GetService<BoardSyncCoordinator>() is { } sync)
        {
            sync.RequestSync();
        }
    }

    private static void SetSyncActive(bool active)
    {
        if (GetService<IBoardSyncRequestor>() is { } sync)
        {
            sync.SetActive(active);
        }
    }

    private static void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs e)
    {
        if (e.NetworkAccess is NetworkAccess.Internet or NetworkAccess.ConstrainedInternet)
        {
            RequestHubAndSync();
        }
    }

    private static void RequestDailyReminderReschedule()
    {
        if (GetService<MauiDailyReminderService>() is { } scheduler)
        {
            _ = RunStartupTaskAsync("daily reminder reschedule", scheduler.SynchronizeAsync);
        }
    }

    private static void RequestTodayDailiesWidgetRefresh()
    {
        if (GetService<MauiTodayDailiesWidgetService>() is { } widget)
        {
            widget.Start();
            widget.RequestRefresh();
        }
    }

    private static async Task RunStartupTaskAsync(string name, Func<CancellationToken, Task> task)
    {
        var logger = GetService<ILoggerFactory>()?.CreateLogger("App");
        try
        {
            await task(CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Startup tasks are best-effort, board operations retry lazily.
            logger?.LogWarning(ex, "Startup task {TaskName} failed.", name);
        }
    }
}
