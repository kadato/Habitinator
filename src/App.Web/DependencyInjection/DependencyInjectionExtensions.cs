using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;
using App.Shared.RCL.Services.CommandPalette;
using App.Web.Auth;
using App.Web.Data;
using App.Web.Services;

using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

using Npgsql;

namespace App.Web.DependencyInjection;

public static class DependencyInjectionExtensions
{
    public static IServiceCollection AddWebOptions(this IServiceCollection services, IConfiguration _, IWebHostEnvironment environment)
    {
        services.AddOptions<JwtOptions>()
            .BindConfiguration(JwtOptions.SectionName)
            .ValidateDataAnnotations()
            .Validate(options =>
            {
                if (!environment.IsDevelopment())
                {
                    var key = options.SigningKey;
                    if (string.Equals(key, "replace-with-long-random-key-change-in-production", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(key, "replace-this-with-a-long-random-64-char-minimum-key", StringComparison.OrdinalIgnoreCase) ||
                        key.Contains("replace-", StringComparison.OrdinalIgnoreCase))
                    {
                        return false; // Validation fails
                    }
                }
                return true;
            }, "JWT SigningKey must be changed in non-development environments.")
            .ValidateOnStart();

        services.AddOptions<SitePublicOptions>()
            .BindConfiguration(SitePublicOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<DemoUserOptions>()
            .BindConfiguration(DemoUserOptions.SectionName)
            .ValidateOnStart();

        services.PostConfigure<DemoUserOptions>(static o =>
        {
            var defaults = new DemoUserOptions();
            if (string.IsNullOrWhiteSpace(o.Email))
            {
                o.Email = defaults.Email;
            }

            if (string.IsNullOrWhiteSpace(o.Password))
            {
                o.Password = defaults.Password;
            }
        });

        services.AddOptions<BoardMaintenanceOptions>()
            .BindConfiguration(BoardMaintenanceOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<DemoInitializationOptions>()
            .BindConfiguration(DemoInitializationOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<DemoGuestCloneOptions>()
            .BindConfiguration(DemoGuestCloneOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<PostgresOptions>()
            .BindConfiguration(PostgresOptions.SectionName)
            .ValidateOnStart();

        services.AddOptions<AiQuotaOptions>()
            .BindConfiguration(AiQuotaOptions.SectionName)
            .Validate(options => options.SharedKeyDailyRequests > 0
                                 && options.SharedKeyDailyTokens > 0
                                 && options.GuestSharedKeyDailyRequests > 0
                                 && options.GuestSharedKeyDailyTokens > 0,
                "AI quota limits must be positive numbers.")
            .ValidateOnStart();

        return services;
    }

    public static IServiceCollection AddPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        var dbConnectionString = PostgresResilienceConnectionString.EnsureColdStartTimeouts(
            PostgresMigrationConnectionStrings.ResolvePrimary(configuration));

        services.AddNpgsqlDataSource(dbConnectionString, builder =>
        {
            builder.EnableDynamicJson();
        });

        services.AddDbContext<ApplicationDbContext>(
            (sp, options) =>
            {
                var dataSource = sp.GetRequiredService<NpgsqlDataSource>();
                options.UseNpgsql(dataSource, PostgresDbContextOptions.ConfigureNpgsqlResilience);
            },
            contextLifetime: ServiceLifetime.Scoped,
            optionsLifetime: ServiceLifetime.Singleton);

        services.AddDbContextFactory<ApplicationDbContext>(
            (sp, options) =>
            {
                var dataSource = sp.GetRequiredService<NpgsqlDataSource>();
                options.UseNpgsql(dataSource, PostgresDbContextOptions.ConfigureNpgsqlResilience);
            });

        return services;
    }

    public static IServiceCollection AddApplicationServices(
        this IServiceCollection services,
        IWebHostEnvironment environment,
        IConfiguration? configuration = null)
    {
        services.AddSingleton<JwtTokenService>();
        services.AddSingleton<IOAuthService, OAuthService>();
        services.AddSingleton<IClock, SystemClock>();
        services.AddScoped<IUserDayService, UserDayService>();
        services.AddScoped<GlobalTimerService>();
        services.AddSingleton<IAppWindowProgressService, FallbackAppWindowProgressService>();
        services.AddSingleton<IAppUpdaterService, FallbackAppUpdaterService>();
        services.AddScoped<ITimerSessionLogService, TimerSessionLogService>();
        services.AddHttpContextAccessor();
        services.AddScoped<IRemoteBoardRefreshService, RemoteBoardRefreshService>();
        services.AddSingleton<IBoardSyncStatus, NoOpBoardSyncStatus>();
        services.AddSingleton<IBoardLocalStoreLifecycle, NoOpBoardLocalStoreLifecycle>();
        services.AddSingleton<IBoardSyncRequestor, NoOpBoardSyncRequestor>();
        services.AddSingleton<IOfflineStatisticsProvider, UnavailableOfflineStatisticsProvider>();
        services.AddScoped<BoardSyncStatus>();
        services.AddScoped<BoardSyncPausePreference>();
        services.AddScoped<BoardRemoteNotifyBridge>();
        services.AddSingleton(sp => new MemoryCacheStore<CachedBoardSnapshot>(
            sp.GetRequiredService<IMemoryCache>(),
            "snapshot_",
            TimeSpan.FromMinutes(5)));
        services.AddSingleton(sp => new MemoryCacheStore<CachedStreakMap>(
            sp.GetRequiredService<IMemoryCache>(),
            "streak_map_",
            TimeSpan.FromMinutes(5)));
        var enableCrossInstance = configuration?.GetValue<bool>(
            $"{PostgresOptions.SectionName}:{nameof(PostgresOptions.EnableCrossInstanceNotifications)}") ?? false;

        services.AddSingleton<CalendarFeedCache>();
        services.AddSingleton<ActivityStatisticsCache>();
        services.AddSingleton<IBoardCacheInvalidator, BoardCacheInvalidator>();
        services.AddSingleton<WebInstanceId>();
        if (enableCrossInstance)
        {
            services.AddSingleton<ICacheInvalidationPublisher, PostgresCacheInvalidationPublisher>();
            services.AddSingleton<IBoardFanoutPublisher, PostgresBoardFanoutPublisher>();
        }
        else
        {
            services.AddSingleton<ICacheInvalidationPublisher, NoOpCacheInvalidationPublisher>();
            services.AddSingleton<IBoardFanoutPublisher, NoOpBoardFanoutPublisher>();
        }

        services.AddSingleton<IBoardHubFanout, BoardHubFanout>();
        services.AddSingleton<IBoardChangeNotifier, BoardChangeNotifier>();
        services.AddSingleton<DemoGuestCloneActivityTracker>();
        services.AddScoped<DailyStreakCalculationService>();
        services.AddScoped<BoardPersistenceService>();
        services.AddScoped<BoardSyncDeltaService>();
        services.AddScoped<IInitialBoardLoadGate, InitialBoardLoadGate>();
        services.AddScoped<BoardIdempotencyService>();
        services.AddScoped<DemoGuestCloneService>();

        if (!environment.IsEnvironment(AppEnvironment.Testing))
        {
            if (enableCrossInstance)
            {
                services.AddHostedService<CacheInvalidationListener>();
            }

            services.AddHostedService<DemoDataInitializationHostedService>();
            services.AddHostedService<DemoGuestCloneCleanupHostedService>();
        }

        services.AddHostedService<BoardMaintenanceHostedService>();
        services.AddHostedService<AiApiKeyEncryptionHostedService>();
        services.AddScoped<IUndoHistoryStore, UndoHistoryStore>();
        services.AddScoped<IUndoService, UndoService>();
        services.AddScoped<WebBoardDataService>();
        services.AddScoped<IBoardDataService>(sp =>
        {
            var inner = sp.GetRequiredService<WebBoardDataService>();
            var undoService = sp.GetRequiredService<IUndoService>();
            return new UndoableBoardDataService(inner, undoService);
        });
        services.AddScoped<IBoardReadService>(sp => sp.GetRequiredService<IBoardDataService>());
        services.AddScoped<IBoardMutationService>(sp => sp.GetRequiredService<IBoardDataService>());

        services.AddScoped<ActivityStatisticsService>();
        services.AddScoped<IActivityStatisticsReader, WebActivityStatisticsReader>();
        services.AddScoped<IActivityEventStore, LocalActivityEventStore>();
        services.AddScoped<IUserActivityLogService, WebUserActivityLogService>();
        services.AddScoped<INotificationSettingsService, WebNotificationSettingsService>();
        services.AddScoped<IUserPreferencesService, WebUserPreferencesService>();
        services.AddScoped<IUserNotifier, UserNotifier>();
        services.AddScoped<IFocusTimerClientAlerts, FocusTimerClientAlerts>();
        services.AddScoped<ILocalSettingsStore, ServerLocalSettingsStore>();
        services.AddScoped<IDailyRetroPromptStore, JsDailyRetroPromptStore>();
        services.AddScoped<IClientSessionProvider, ClientSessionProvider>();
        services.AddScoped<IUserTimeZoneService, ServerTimeZoneService>();
        services.AddScoped<INotificationSettingsRules, NotificationSettingsRules>();
        services.AddScoped<IUserDateFormatService, UserDateFormatService>();
        services.AddScoped<UserDataExportService>();
        services.AddScoped<IUserDataExportService, WebUserDataExportService>();
        services.AddScoped<UserDataImportService>();
        services.AddScoped<IUserDataImportService, WebUserDataImportService>();
        services.AddScoped<ICalendarFeedService, CalendarFeedService>();
        services.AddScoped<IBoardColumnStateStore, JsBoardColumnStateStore>();
        services.AddScoped<IUpcomingViewStateStore, UpcomingViewStateStore>();
        services.AddScoped<BoardUiSessionState>();
        services.AddScoped<MobileBackHandler>();
        services.AddScoped<IQuickAddRequestStore, QuickAddRequestStore>();
        services.AddScoped<ICommandPaletteService, CommandPaletteService>();
        services.AddScoped<AiAssistantService>();
        services.AddScoped<IAiAssistantService, WebAiAssistantService>();
        services.AddSingleton<AiApiKeyProtector>();
        services.AddSingleton<BulkArchiveConfirmationService>();
        services.AddScoped<AiQuotaService>();
        services.AddOptions<SmtpOptions>().BindConfiguration(SmtpOptions.SectionName);
        services.AddSingleton<IEmailSender>(sp =>
        {
            var smtp = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<SmtpOptions>>().Value;
            if (string.IsNullOrWhiteSpace(smtp.Host))
            {
                return sp.GetRequiredService<LoggingEmailSender>();
            }

            return sp.GetRequiredService<SmtpEmailSender>();
        });
        services.AddSingleton<LoggingEmailSender>();
        services.AddSingleton<SmtpEmailSender>();
        services.AddHttpClient();
        services.AddSharedValidation();
        services.AddValidation();

        return services;
    }

    public static IServiceCollection AddWebAuthenticationAndAuthorization(
        this IServiceCollection services,
        IConfiguration configuration,
        IWebHostEnvironment environment)
    {
        services.AddIdentityCore<ApplicationUser>(options =>
            {
                options.Password.RequiredLength = 8;
                options.Password.RequireUppercase = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireDigit = false;
                options.Password.RequireNonAlphanumeric = false;
                options.Password.RequiredUniqueChars = 1;
                options.Lockout.MaxFailedAccessAttempts = 5;
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddSignInManager()
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddDefaultTokenProviders();

        var authBuilder = services.AddAuthentication(options =>
        {
            options.DefaultScheme = IdentityConstants.ApplicationScheme;
            options.DefaultAuthenticateScheme = IdentityConstants.ApplicationScheme;
            options.DefaultChallengeScheme = IdentityConstants.ApplicationScheme;
        });

        authBuilder.AddIdentityCookies();

        services.ConfigureApplicationCookie(o => ConfigureAuthCookie(o, environment));
        services.ConfigureExternalCookie(o => ConfigureAuthCookie(o, environment));

        authBuilder.AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
        {
            var jwt = configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateIssuerSigningKey = true,
                ValidateLifetime = true,
                ValidIssuer = jwt.Issuer,
                ValidAudience = jwt.Audience,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey))
            };
            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = ReadJwtFromQueryWhenMissingAsync,
                OnChallenge = AppendMcpChallengeAsync,
                OnTokenValidated = ValidateMcpTokenAsync
            };
        });

        services.AddAuthorizationBuilder()
            .AddPolicy("BoardOrJwt", policy =>
            {
                policy.AddAuthenticationSchemes(IdentityConstants.ApplicationScheme, JwtBearerDefaults.AuthenticationScheme);
                policy.RequireAuthenticatedUser();
            });

        return services;
    }

    private static Task ReadJwtFromQueryWhenMissingAsync(MessageReceivedContext context)
    {
        if (!string.IsNullOrEmpty(context.Token))
        {
            return Task.CompletedTask;
        }

        var accessToken = context.Request.Query["access_token"];
        var path = context.Request.Path;
        if (path.StartsWithSegments("/hubs") && !string.IsNullOrEmpty(accessToken))
        {
            context.Token = accessToken;
        }

        return Task.CompletedTask;
    }

    private static Task AppendMcpChallengeAsync(JwtBearerChallengeContext context)
    {
        if (context.Request.Path.StartsWithSegments("/mcp"))
        {
            var services = context.HttpContext.RequestServices;
            var site = services.GetRequiredService<IOptions<SitePublicOptions>>().Value;
            var environment = services.GetRequiredService<IHostEnvironment>();
            var baseUrl = OAuthApiRoutes.ResolveBaseUrl(context.HttpContext, site, environment);
            var metadataUrl = $"{baseUrl}/.well-known/oauth-protected-resource";
            context.Response.Headers.Append("WWW-Authenticate", $"Bearer realm=\"habitinator\", error=\"invalid_token\", resource_metadata=\"{metadataUrl}\"");
        }

        return Task.CompletedTask;
    }

    private static async Task ValidateMcpTokenAsync(TokenValidatedContext context)
    {
        // Personal MCP tokens carry the registry row id as jti. Login JWTs
        // have no jti and skip this check. A missing or revoked row fails auth.
        var jti = context.Principal?.FindFirst(JwtRegisteredClaimNames.Jti)?.Value;
        if (jti is null || !Guid.TryParse(jti, out var tokenId))
        {
            return;
        }

        using var scope = context.HttpContext.RequestServices.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var row = await db.McpTokens.FindAsync([tokenId], context.HttpContext.RequestAborted);
        if (row is null || row.RevokedAtUtc is not null)
        {
            context.Fail("MCP token is revoked or unknown. Generate a new one.");
            return;
        }

        if (context.Principal?.Identity is ClaimsIdentity identity && !identity.HasClaim(c => c.Type == "scope"))
        {
            identity.AddClaim(new Claim("scope", row.Scope ?? App.Shared.RCL.Models.McpTokenScopes.Full));
        }

        var now = DateTimeOffset.UtcNow;
        if (row.LastUsedAtUtc is null || (now - row.LastUsedAtUtc.Value) > TimeSpan.FromMinutes(1))
        {
            row.LastUsedAtUtc = now;
            await db.SaveChangesAsync(context.HttpContext.RequestAborted);
        }
    }

    private static void ConfigureAuthCookie(CookieAuthenticationOptions options, IWebHostEnvironment environment)
    {
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = environment.IsDevelopment() || environment.IsEnvironment(AppEnvironment.Testing)
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;
        // The default /Account/Login route does not exist in this app. Browser
        // navigations go to the real sign-in page.
        options.LoginPath = "/auth/login";
        options.Events = new CookieAuthenticationEvents
        {
            // Fetch and SignalR callers cannot use a login redirect. Following it lands
            // on an HTML page and hides the auth failure. Answer with the status instead.
            // JwtBearer challenges the same endpoints and adds WWW-Authenticate.
            OnRedirectToLogin = static context =>
                RedirectOrStatusAsync(context, StatusCodes.Status401Unauthorized),
            OnRedirectToAccessDenied = static context =>
                RedirectOrStatusAsync(context, StatusCodes.Status403Forbidden),
        };
    }

    private static Task RedirectOrStatusAsync(
        Microsoft.AspNetCore.Authentication.RedirectContext<CookieAuthenticationOptions> context, int statusCode)
    {
        var path = context.Request.Path;
        if (path.StartsWithSegments("/api") || path.StartsWithSegments("/hubs"))
        {
            context.Response.StatusCode = statusCode;
            return Task.CompletedTask;
        }

        context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    }
}
