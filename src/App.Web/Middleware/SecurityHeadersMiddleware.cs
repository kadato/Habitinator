namespace App.Web.Middleware;

public sealed class SecurityHeadersMiddleware(RequestDelegate next, IWebHostEnvironment environment)
{
    public Task InvokeAsync(HttpContext context)
    {
        var headers = context.Response.Headers;

        var host = context.Request.Host.Value;
        var connectSrc = $"connect-src 'self' wss://{host} ws://{host}";
        if (environment.IsDevelopment())
        {
            // The WebAssembly debugger fetches runtime source files from the dotnet/runtime repository.
            connectSrc += " https://raw.githubusercontent.com";
        }

        var isOAuthAuthorize = context.Request.Path.StartsWithSegments("/oauth/authorize", StringComparison.OrdinalIgnoreCase);
        var formAction = isOAuthAuthorize
            ? "form-action 'self' https: http: cursor: claude: vscode:"
            : "form-action 'self'";

        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
        headers["Permissions-Policy"] =
            "camera=(), microphone=(), geolocation=(), payment=(), usb=()";
        headers.XFrameOptions = "DENY";
#pragma warning disable S7039 // Suppress Content Security Policies restriction warning for Blazor Server compatibility
        headers.ContentSecurityPolicy =
            "default-src 'self'; " +
            "base-uri 'self'; " +
            $"{formAction}; " +
            "frame-ancestors 'none'; " +
            "img-src 'self' data: blob:; " +
            "font-src 'self' data: https://fonts.gstatic.com; " +
            "style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; " +
            "script-src 'self' 'unsafe-inline' 'wasm-unsafe-eval'; " +
            $"{connectSrc}; " +
            "object-src 'none'; " +
            "upgrade-insecure-requests";
#pragma warning restore S7039

        return next(context);
    }
}
