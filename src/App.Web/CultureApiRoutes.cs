using App.Shared.RCL.Localization;

using Microsoft.AspNetCore.Localization;

namespace App.Web;

/// <summary>Sets the UI language cookie and returns to the page that asked for the change.</summary>
internal static class CultureApiRoutes
{
    internal static void MapCultureApi(this WebApplication app)
    {
        app.MapGet("/api/culture", (HttpContext context, string? culture, string? returnUrl) =>
        {
            var language = AppCulture.Resolve(culture);
            var cookieValue = CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(language));
            context.Response.Cookies.Append(
                AppCulture.CookieName,
                cookieValue,
                new CookieOptions
                {
                    Path = "/",
                    Expires = DateTimeOffset.UtcNow.AddYears(1),
                    HttpOnly = true,
                    IsEssential = true,
                    SameSite = SameSiteMode.Lax,
                    Secure = true
                });

            return Results.Redirect(IsLocalPath(returnUrl) ? returnUrl! : "/");
        }).AllowAnonymous();
    }

    /// <summary>Only a site-relative path is accepted, so the redirect cannot leave the app.</summary>
    private static bool IsLocalPath(string? returnUrl) =>
        !string.IsNullOrWhiteSpace(returnUrl)
        && returnUrl.StartsWith('/')
        && !returnUrl.StartsWith("//", StringComparison.Ordinal)
        && !returnUrl.StartsWith("/\\", StringComparison.Ordinal);
}
