using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;
using App.Web.Client;
using App.Web.Client.Services;

using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.AspNetCore.Components.WebAssembly.Services;
using Microsoft.JSInterop;

var builder = WebAssemblyHostBuilder.CreateDefault(args);

#if HABITINATOR_STANDALONE
builder.RootComponents.Add<Routes>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");
#endif

// Suppress verbose HttpClient logs, only show warnings and errors
builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.AspNetCore.Authorization", LogLevel.Warning);

// Register MudBlazor services
builder.Services.AddHabitinatorMudServices();

// Loads the assembly for the Settings, Statistics, and Upcoming pages on hover or first navigation.
builder.Services.AddScoped<LazyAssemblyLoader>();
builder.Services.AddScoped<IFeatureAssemblyPreloader, WasmFeatureAssemblyPreloader>();

// The named "api" HttpClient uses the host base URL. In standalone builds,
// an optional custom server URL from localStorage overrides it.
// BoardHubConnectionHeaderHandler adds the SignalR connection id to mutations,
// so the server does not notify the tab that sent them.
Uri baseUri = new(builder.HostEnvironment.BaseAddress);
builder.Services.AddTransient<BoardHubConnectionHeaderHandler>();
builder.Services.AddHttpClient("api", (sp, client) =>
{
#if HABITINATOR_STANDALONE
    var configured = sp.GetRequiredService<ILocalSettingsStore>().Read("habitinator.server.url.v1");
    if (Uri.TryCreate(configured, UriKind.Absolute, out var customUri)
        && (customUri.Scheme == Uri.UriSchemeHttp || customUri.Scheme == Uri.UriSchemeHttps))
    {
        client.BaseAddress = new Uri(string.Concat(customUri.AbsoluteUri.TrimEnd('/'), '/'));
        return;
    }
#endif
    client.BaseAddress = baseUri;
})
    .AddHttpMessageHandler<BoardHubConnectionHeaderHandler>();

// Register platform abstractions
builder.Services.AddSingleton<ILocalSettingsStore, WasmLocalSettingsStore>();
builder.Services.AddScoped<IClientSessionProvider, ClientSessionProvider>();
builder.Services.AddScoped<ICurrentUserKeyProvider, WasmCurrentUserKeyProvider>();
builder.Services.AddScoped<IBoardLocalStore, IndexedDbBoardLocalStore>();
builder.Services.AddScoped<IActivityEventLocalStore, IndexedDbActivityEventLocalStore>();
builder.Services.AddScoped<IBoardSyncLeaseProvider, WasmBoardSyncLeaseProvider>();

// Register authentication state providers
builder.Services.AddAuthorizationCore();
// Registered under the concrete type too so the API handler can expire the session
// on a 401 against the same instance the UI observes.
builder.Services.AddScoped<WasmAuthenticationStateProvider>();
builder.Services.AddScoped<AuthenticationStateProvider>(
    sp => sp.GetRequiredService<WasmAuthenticationStateProvider>());
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<ClientSessionActions>();

// Shared client services. WebAssembly scopes live for the app lifetime.
builder.Services.AddHabitinatorClientCore(
    ServiceLifetime.Scoped,
    isOfflineProbe: sp => sp.GetRequiredService<IBoardLocalStore>() is IndexedDbBoardLocalStore wasm && !wasm.IsOnline());

// Platform-only services.
builder.Services.AddSingleton<IAppWindowProgressService, FallbackAppWindowProgressService>();
builder.Services.AddSingleton<IAppUpdaterService, FallbackAppUpdaterService>();

var host = builder.Build();
try
{
    var js = host.Services.GetRequiredService<IJSRuntime>();
    // The server writes the resolved language on <html lang>, so the browser renders
    // the same language the server prerendered. Use synchronous in-process interop
    // to avoid two async round trips before the interactive root mounts.
    if (js is IJSInProcessRuntime syncJs)
    {
        AppCulture.Apply(syncJs.Invoke<string?>("habitinatorDocumentLanguage"));
        syncJs.InvokeVoid("habitinatorSetWasmLoaded");
    }
    else
    {
        AppCulture.Apply(await js.InvokeAsync<string?>("habitinatorDocumentLanguage"));
        await js.InvokeVoidAsync("habitinatorSetWasmLoaded");
    }
}
catch (Exception ex)
{
    // Culture and JS interop are best effort; keep starting the app if a helper is missing.
    host.Services.GetRequiredService<ILoggerFactory>()
        .CreateLogger("App.Web.Client.Startup")
        .LogWarning(ex, "Startup culture or WASM-loaded notification failed.");
}
await host.RunAsync();
