using App.LocalBoard.Sqlite;
using App.LocalBoard.Sqlite.Data;
using App.MAUI.Services;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
#pragma warning disable IDE0005 // Required by Android TFM, not auto-imported there
using Microsoft.Extensions.Logging;
#pragma warning restore IDE0005

using Plugin.LocalNotification;
using Plugin.LocalNotification.Core;
using Plugin.LocalNotification.Core.Models;
using Plugin.LocalNotification.Core.Models.AndroidOption;
using Plugin.LocalNotification.Core.Models.AppleOption;
using Plugin.LocalNotification.EventArgs;

namespace App.MAUI;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        // Run before the app resolves the notification category and channel text, so both use the
        // language the user picked instead of the device language.
        MauiCulture.ApplySavedLanguage();
        AddEmbeddedAppSettings(builder);
        builder
            .UseMauiApp<App>()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("Karla-Regular.ttf", "Karla");
                fonts.AddFont("Karla-Medium.ttf", "KarlaMedium");
                fonts.AddFont("Karla-Bold.ttf", "KarlaBold");
            });
        builder.UseLocalNotification(config =>
        {
            _ = config.AddCategory(new NotificationCategory(NotificationCategoryType.Reminder)
            {
                ActionList =
                [
                    new(DailyReminderActionIds.Complete)
                    {
                        Title = Loc.System["Done"],
                        Android = { LaunchAppWhenTapped = true },
                        Apple = { Action = AppleActionType.Foreground }
                    },
                    new(DailyReminderActionIds.Skip)
                    {
                        Title = Loc.System["Skip"],
                        Android = { LaunchAppWhenTapped = true },
                        Apple = { Action = AppleActionType.Foreground }
                    }
                ]
            });
            _ = config.AddAndroid(a => a.AddChannel(new AndroidNotificationChannelRequest
            {
                Id = MauiDailyReminderService.AndroidChannelId,
                Name = Loc.System["Daily reminder"],
                Description = Loc.System["Dailies due and to-dos with deadlines"]
            }));
        });

        builder.Services.AddMauiBlazorWebView();
        builder.Services.AddHabitinatorMudServices();
        var apiBase = MauiAppSettings.ResolveApiBaseUrl(builder.Configuration).TrimEnd('/') + "/";
        builder.Services.AddSingleton<IAuthTokenStore, AuthTokenStore>();
        builder.Services.AddSingleton<ILocalSettingsStore, MauiLocalSettingsStore>();
        builder.Services.AddSingleton(sp =>
            new MauiApiEndpointOptions(apiBase, sp.GetRequiredService<ILocalSettingsStore>()));
        builder.Services.AddSingleton<IClientSessionProvider>(sp => sp.GetRequiredService<IApiSession>());
        var localBoardDbPath = Path.Combine(FileSystem.AppDataDirectory, "habitinator-board-local.db");
        builder.Services.AddDbContextFactory<LocalBoardDbContext>(o =>
            o.UseSqlite($"Data Source={localBoardDbPath}"));
        builder.Services.AddSingleton<ICurrentUserKeyProvider, MauiCurrentUserKeyProvider>();
        builder.Services.AddSingleton<IBoardLocalStore, SqliteBoardLocalStore>();
        builder.Services.AddSingleton<IActivityEventLocalStore, SqliteActivityEventLocalStore>();

        // Shared client services. MAUI singletons are needed because platform services
        // hold the board service for the app lifetime.
        builder.Services.AddHabitinatorClientCore(
            ServiceLifetime.Singleton,
            isOfflineProbe: _ =>
            {
                try
                {
                    return Connectivity.Current.NetworkAccess != NetworkAccess.Internet;
                }
                catch
                {
                    return false;
                }
            });

        // Platform-only services.
        builder.Services.AddSingleton<MauiBoardHubService>();
        builder.Services.AddSingleton<MauiDailyReminderService>();
        builder.Services.AddSingleton<MauiTodayDailiesWidgetService>();
        builder.Services.AddTransient<DynamicBaseAddressHandler>();
        builder.Services.AddTransient<AuthMessageHandler>();
        builder.Services.AddTransient<ClearSessionOnUnauthorizedHandler>();
        builder.Services.AddHttpClient("apiAuth", (sp, c) =>
                c.BaseAddress = new Uri(sp.GetRequiredService<MauiApiEndpointOptions>().BaseUrlWithTrailingSlash))
            .AddHttpMessageHandler<DynamicBaseAddressHandler>();
        builder.Services.AddHttpClient("api", (sp, c) =>
                c.BaseAddress = new Uri(sp.GetRequiredService<MauiApiEndpointOptions>().BaseUrlWithTrailingSlash))
            .AddHttpMessageHandler<DynamicBaseAddressHandler>()
            .AddHttpMessageHandler<AuthMessageHandler>()
            .AddHttpMessageHandler<ClearSessionOnUnauthorizedHandler>()
            .AddStandardResilienceHandler(static options =>
            {
                options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(30);
                options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(60);
                options.CircuitBreaker.SamplingDuration = TimeSpan.FromMinutes(2);
            });
        builder.Services.AddSingleton<ApiAuthService>();
        builder.Services.AddSingleton<IApiSession, ApiSession>();

#if WINDOWS
        builder.Services.AddSingleton<IAppWindowProgressService, global::App.MAUI.Platforms.Windows.WindowsAppWindowProgressService>();
#else
        builder.Services.AddSingleton<IAppWindowProgressService, Services.MauiAppWindowProgressService>();
#endif
        builder.Services.AddOptions<MauiAppUpdaterOptions>()
            .BindConfiguration(MauiAppUpdaterOptions.SectionName);
        builder.Services.AddSingleton<IAppUpdaterService, Services.MauiAppUpdaterService>();

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
        builder.Logging.AddProvider(new DebugFileLoggerProvider(
            Path.Combine(FileSystem.AppDataDirectory, "debug.log")));
#endif

        var app = builder.Build();
        // The plugin reports a dropped reminder only through this hook.
        LocalNotificationLogger.Logger = app.Services
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger("Plugin.LocalNotification");
        // Subscribe before the first activity exists. The plugin raises the tapped event from the
        // activity's OnCreate, which runs before App.OnStart resolves the reminder service, so a
        // subscription inside that service missed the tap that started the app.
        LocalNotificationCenter.Current.NotificationActionTapped += OnNotificationActionTapped;
        // The digest is the only scheduled reminder; this hook turns its delivery into the group.
        LocalNotificationCenter.Current.NotificationReceiving = OnNotificationShowingAsync;
        return app;
    }

    private static void OnNotificationActionTapped(NotificationActionEventArgs e)
    {
        if (IPlatformApplication.Current?.Services is not { } services
            || services.GetService(typeof(MauiDailyReminderService)) is not MauiDailyReminderService scheduler)
        {
            return;
        }

        _ = scheduler.HandleActionAsync(e.ActionId, e.Request);
    }

    private static async Task<NotificationEventReceivingArgs> OnNotificationShowingAsync(NotificationRequest request)
    {
        try
        {
            if (IPlatformApplication.Current?.Services is { } services)
            {
                // A process started by the alarm can reach here before App.OnStart loads the
                // session, and the board store needs the user key to find today's dailies.
                if (services.GetService(typeof(IApiSession)) is IApiSession session && !session.IsReady)
                {
                    await session.LoadAsync();
                }

                if (services.GetService(typeof(MauiDailyReminderService)) is MauiDailyReminderService scheduler)
                {
                    await scheduler.PublishReminderChildrenAsync(request);
                }
            }
        }
        catch (Exception ex)
        {
            // A failed fan-out must not stop the digest itself from being shown.
            IPlatformApplication.Current?.Services
                .GetService<ILoggerFactory>()?
                .CreateLogger("MauiProgram")
                .LogWarning(ex, "Could not prepare the per-daily reminder notifications.");
        }

        // The plugin reads Request from the result and replaces the outgoing request with it, and the
        // property defaults to an empty request. Echo the request back or the notification loses its
        // id, title, and body.
        return new NotificationEventReceivingArgs { Handled = false, Request = request };
    }

    private static void AddEmbeddedAppSettings(MauiAppBuilder builder)
    {
        var assembly = typeof(MauiProgram).Assembly;
        AddEmbeddedJsonIfPresent(assembly, builder, "appsettings.json");
        // Platform-specific overrides. Only the Android file is embedded in the Android build.
        AddEmbeddedJsonIfPresent(assembly, builder, "appsettings.Android.json");
        AddEmbeddedJsonIfPresent(assembly, builder, "appsettings.Release.json");
    }

    private static void AddEmbeddedJsonIfPresent(System.Reflection.Assembly assembly, MauiAppBuilder builder,
        string suffix)
    {
        var resourceName = assembly
            .GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        if (resourceName is null)
        {
            return;
        }

        using var stream = assembly.GetManifestResourceStream(resourceName);
        if (stream is not null)
        {
            builder.Configuration.AddJsonStream(stream);
        }
    }
}
