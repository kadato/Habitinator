using System.Globalization;
using System.Threading.RateLimiting;

using App.Web;
using App.Web.Auth;
using App.Web.DependencyInjection;
using App.Web.Mcp;
using App.Web.Services;
using App.Web.Tooling;

using Azure.Monitor.OpenTelemetry.AspNetCore;

using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;

using MudBlazor;
using MudBlazor.Services;

using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddMemoryCache();
builder.Services.AddDataProtection()
    .SetApplicationName("Habitinator")
    .PersistKeysToFileSystem(new DirectoryInfo(ResolveDataProtectionKeysPath(builder)));
builder.Services.AddRazorComponents()
    .AddInteractiveWebAssemblyComponents();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();
builder.Services.AddMudServices(config =>
{
    config.SnackbarConfiguration.PositionClass = Defaults.Classes.Position.BottomLeft;
    config.SnackbarConfiguration.ShowTransitionDuration = 100;
    config.SnackbarConfiguration.HideTransitionDuration = 100;
    config.SnackbarConfiguration.NewestOnTop = true;
});

builder.Services.Configure<Microsoft.AspNetCore.Builder.RequestLocalizationOptions>(options =>
{
    options.SetDefaultCulture(AppCulture.DefaultLanguage);
    options.AddSupportedCultures([.. AppCulture.SupportedLanguages]);
    options.AddSupportedUICultures([.. AppCulture.SupportedLanguages]);
    options.RequestCultureProviders.Insert(0, new Microsoft.AspNetCore.Localization.CookieRequestCultureProvider
    {
        CookieName = AppCulture.CookieName
    });
});

builder.Services.AddWebOptions(builder.Configuration, builder.Environment);
builder.Services.AddPersistence(builder.Configuration);
builder.Services.AddWebAuthenticationAndAuthorization(builder.Configuration, builder.Environment);
builder.Services.AddApplicationServices(builder.Environment, builder.Configuration);
builder.Services.AddHabitinatorMcp();
builder.Services.AddCors(options =>
{
    options.AddPolicy("McpPublic", policy =>
    {
        policy.SetIsOriginAllowed(Program.IsAllowedMcpOrigin)
            .WithMethods("GET", "POST", "DELETE", "OPTIONS")
            .AllowAnyHeader()
            .WithExposedHeaders("WWW-Authenticate", "Mcp-Session-Id", "MCP-Protocol-Version");
    });

    var allowedWebOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
    if (allowedWebOrigins.Length > 0)
    {
        options.AddPolicy("WebClient", policy =>
        {
            policy.WithOrigins(allowedWebOrigins)
                .AllowAnyMethod()
                .AllowAnyHeader()
                .AllowCredentials();
        });
    }
});
builder.Services.AddSignalR();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddOpenApiDocument();

var otlpEndpoint = builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
var aiConnection = builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"];
if (!string.IsNullOrWhiteSpace(aiConnection))
{
    // Application Insights replaces the OTLP pipeline. It brings its own
    // ASP.NET Core, HTTP, and Entity Framework Core instrumentation.
    builder.Services.AddOpenTelemetry().UseAzureMonitor();
}
else
{
    Program.ConfigureTelemetry(builder.Services, otlpEndpoint);
}
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, AppJsonSerializerContext.Default);
});

builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<Microsoft.AspNetCore.ResponseCompression.ZstandardCompressionProvider>();
    options.Providers.Add<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProvider>();
    options.Providers.Add<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProvider>();
    options.MimeTypes = Microsoft.AspNetCore.ResponseCompression.ResponseCompressionDefaults.MimeTypes.Concat(
        ResponseCompressionMimeTypes);
});

builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.ZstandardCompressionProviderOptions>(options =>
{
    options.CompressionOptions = new System.IO.Compression.ZstandardCompressionOptions
    {
        Quality = 1
    };
});

builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProviderOptions>(options =>
{
    // Compress dynamic responses only. MapStaticAssets precompresses static assets.
    // Optimal Brotli costs more CPU on every request, and the App Service plan has
    // one vCPU.
    options.Level = System.IO.Compression.CompressionLevel.Fastest;
});

builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProviderOptions>(options =>
{
    options.Level = System.IO.Compression.CompressionLevel.Fastest;
});

builder.Services.AddHsts(options =>
{
    options.MaxAge = TimeSpan.FromDays(365);
    options.IncludeSubDomains = true;
});

Program.ConfigureRateLimiting(builder.Services, builder.Environment);
var app = builder.Build();

if (app.Environment.IsEnvironment(AppEnvironment.Testing))
{
    await DemoDataSeeder.SeedAsync(app.Services);
}

app.ConfigurePipeline();

app.MapBoardApi();
app.MapCalendarFeedApi();
app.MapCultureApi();
app.MapAuthApi();
app.MapOAuthRoutes();
app.MapActivityApi();
app.MapSettingsApi();
app.MapAiApi();
app.MapHabitinatorMcp();


await app.RunAsync();

// The key ring protects password reset tokens, antiforgery tokens, and stored AI keys.
// Persist it outside the publish directory so a redeploy does not invalidate the tokens.
// Multi-instance deployments must point DataProtection:KeysPath at shared storage.
static string ResolveDataProtectionKeysPath(WebApplicationBuilder builder)
{
    var configured = builder.Configuration["DataProtection:KeysPath"];
    if (!string.IsNullOrWhiteSpace(configured))
    {
        var expanded = Environment.ExpandEnvironmentVariables(configured);
        Directory.CreateDirectory(expanded);
        return expanded;
    }

    var root = builder.Environment.IsEnvironment(AppEnvironment.Testing)
        ? Path.Combine(
            Path.GetTempPath(),
            "habitinator-tests",
            Environment.ProcessId.ToString(CultureInfo.InvariantCulture))
        : Environment.GetEnvironmentVariable("HOME");

    if (string.IsNullOrWhiteSpace(root))
    {
        root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    }

    if (string.IsNullOrWhiteSpace(root))
    {
        root = AppContext.BaseDirectory;
    }

    var path = Path.Combine(root, ".aspnet", "Habitinator", "DataProtection-Keys");
    Directory.CreateDirectory(path);
    return path;
}

/// <summary>Enables <see cref="Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory{TEntryPoint}"/> in integration tests.</summary>
public partial class Program
{
    protected Program() { }

    internal static readonly string[] ResponseCompressionMimeTypes =
        ["application/octet-stream", "application/wasm", "text/calendar", "image/svg+xml", "application/linkset+json"];

    private static readonly HashSet<string> TrustedMcpHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "gemini.google.com",
        "aistudio.google.com",
        "console.cloud.google.com",
        "vertexaisearch.cloud.google.com",
        "claude.ai",
        "chatgpt.com",
        "habitinator.app",
    };

    internal static bool IsAllowedMcpOrigin(string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.IsLoopback && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return true;
        }

        if (uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        return TrustedMcpHosts.Contains(uri.Host)
            || uri.Host.EndsWith(".googleusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    internal static void ConfigureTelemetry(IServiceCollection services, string? otlpEndpoint)
    {
        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService("habitinator-web"))
            .WithTracing(tracing => ConfigureTracing(tracing, otlpEndpoint))
            .WithMetrics(metrics => ConfigureMetrics(metrics, otlpEndpoint))
            .WithLogging(logging =>
            {
                if (!string.IsNullOrWhiteSpace(otlpEndpoint))
                {
                    logging.AddOtlpExporter();
                }
            });
    }

    private static void ConfigureTracing(TracerProviderBuilder tracing, string? otlpEndpoint)
    {
        tracing
            .AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            .AddEntityFrameworkCoreInstrumentation()
            .AddSource(App.Web.Services.AppTelemetry.SourceName);
        if (!string.IsNullOrWhiteSpace(otlpEndpoint))
        {
            tracing.AddOtlpExporter();
        }
    }

    private static void ConfigureMetrics(MeterProviderBuilder metrics, string? otlpEndpoint)
    {
        metrics
            .AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            .AddRuntimeInstrumentation()
            .AddMeter(App.Web.Services.AppTelemetry.MeterName);
        if (!string.IsNullOrWhiteSpace(otlpEndpoint))
        {
            metrics.AddOtlpExporter();
        }
    }

    internal static void ConfigureRateLimiting(IServiceCollection services, IWebHostEnvironment environment)
    {
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, token) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    var seconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
                    context.HttpContext.Response.Headers.RetryAfter =
                        seconds.ToString(CultureInfo.InvariantCulture);
                }

                context.HttpContext.Response.ContentType = "application/json";
                await context.HttpContext.Response.WriteAsJsonAsync(new { detail = "Too many requests. Please try again later." }, token);
            };

            options.AddPolicy("auth", context => CreateAuthPolicy(context, environment));
            options.AddPolicy("guest", context => CreateGuestPolicy(context, environment));
            options.AddPolicy("api", context => CreateApiPolicy(context, environment));
            options.AddPolicy("ai", context => CreateAiPolicy(context, environment));
            options.AddPolicy("mcp", context => CreateMcpPolicy(context, environment));
            options.AddPolicy("calendar-feed", context => CreateCalendarFeedPolicy(context, environment));
        });
    }

    private static RateLimitPartition<string> CreateAuthPolicy(HttpContext context, IWebHostEnvironment environment)
    {
        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown-ip";
        var limit = IsDevOrTest(environment) ? 100 : 20;
        return RateLimitPartition.GetFixedWindowLimiter(ip, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = limit,
            Window = TimeSpan.FromSeconds(10),
            QueueLimit = 0
        });
    }

    private static RateLimitPartition<string> CreateGuestPolicy(HttpContext context, IWebHostEnvironment environment)
    {
        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown-ip";

        // A guest login builds a full demo board. Keep the window tight enough
        // that one client cannot fill the database with copies.
        var limit = IsDevOrTest(environment) ? 1_000 : 20;
        return RateLimitPartition.GetFixedWindowLimiter($"guest:{ip}", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = limit,
            Window = TimeSpan.FromMinutes(10),
            QueueLimit = 0
        });
    }

    private static RateLimitPartition<string> CreateApiPolicy(HttpContext context, IWebHostEnvironment environment)
    {
        var key = AuthenticatedUserId.TryGet(context.User)?.ToString()
                  ?? context.Connection.RemoteIpAddress?.ToString()
                  ?? "unknown";

        var isDevOrTest = IsDevOrTest(environment);
        var limit = isDevOrTest ? 1000 : 300;
        var queueLimit = isDevOrTest ? 50 : 10;

        return RateLimitPartition.GetSlidingWindowLimiter(key, _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = limit,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 6,
            QueueLimit = queueLimit
        });
    }

    private static RateLimitPartition<string> CreateAiPolicy(HttpContext context, IWebHostEnvironment environment)
    {
        var key = AuthenticatedUserId.TryGet(context.User)?.ToString()
                  ?? context.Connection.RemoteIpAddress?.ToString()
                  ?? "unknown";

        // Chat and connection tests are expensive upstream calls. Keep a tighter
        // per-user window than the general API budget so one account cannot burn
        // provider quota in a burst.
        var limit = IsDevOrTest(environment) ? 1000 : 20;

        return RateLimitPartition.GetSlidingWindowLimiter($"ai:{key}", _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = limit,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 4,
            QueueLimit = 0
        });
    }

    private static RateLimitPartition<string> CreateMcpPolicy(HttpContext context, IWebHostEnvironment environment)
    {
        var user = AuthenticatedUserId.TryGet(context.User)?.ToString()
                   ?? context.Connection.RemoteIpAddress?.ToString()
                   ?? "unknown";

        // Routable headers (2026-07-28): Mcp-Name carries the tool name for named
        // invocations. Discovery and list requests omit it. The tool catalog decides
        // which tools are destructive, so a new tool gets the right window.
        var tool = context.Request.Headers["Mcp-Name"].ToString();
        var isDestructive = BoardToolCatalog.FindMcp(tool)?.Destructive == true;
        var key = isDestructive ? $"{user}:write" : $"{user}:read";

        // MCP polling must not starve REST, so the read window is wider than api (300).
        var isDevOrTest = IsDevOrTest(environment);
        int limit;
        if (isDestructive)
        {
            limit = isDevOrTest ? 100 : 60;
        }
        else
        {
            limit = isDevOrTest ? 1000 : 600;
        }

        var queueLimit = isDevOrTest ? 50 : 10;

        return RateLimitPartition.GetSlidingWindowLimiter(key, _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = limit,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 6,
            QueueLimit = queueLimit
        });
    }

    private static RateLimitPartition<string> CreateCalendarFeedPolicy(HttpContext context, IWebHostEnvironment environment)
    {
        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown-ip";

        // Calendar apps poll on their own schedule. This is anonymous and token-scoped,
        // so the IP window is generous but still bounded.
        var limit = IsDevOrTest(environment) ? 1_000 : 120;
        return RateLimitPartition.GetFixedWindowLimiter($"feed:{ip}", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = limit,
            Window = TimeSpan.FromMinutes(5),
            QueueLimit = 0
        });
    }

    private static bool IsDevOrTest(IWebHostEnvironment environment) =>
        environment.IsDevelopment() || environment.IsEnvironment(AppEnvironment.Testing);
}
