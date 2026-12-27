using System.Security.Claims;
using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Auth;
using App.Web.Data;
using App.Web.Services;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace App.Web;

internal static class AuthApiRoutes
{
    private const string BoardOrJwtPolicy = "BoardOrJwt";
    private const string ReturnUrlQueryKey = "returnUrl";
    private const string EmailField = "Email";

    internal static void MapAuthApi(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapRegisterEndpoints();
        endpoints.MapLoginEndpoints();
        endpoints.MapAccountEndpoints();
    }

    private static void MapRegisterEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/auth/register", RegisterAsync).DisableAntiforgery().RequireRateLimiting("auth");
        endpoints.MapPost("/api/auth/register-form", RegisterFormAsync).DisableAntiforgery().RequireRateLimiting("auth");
        endpoints.MapPost("/api/auth/forgot-password", ForgotPasswordAsync).DisableAntiforgery().RequireRateLimiting("auth");
        endpoints.MapPost("/api/auth/forgot-password-form", ForgotPasswordFormAsync).DisableAntiforgery().RequireRateLimiting("auth");
        endpoints.MapPost("/api/auth/reset-password", ResetPasswordAsync).DisableAntiforgery().RequireRateLimiting("auth");
        endpoints.MapPost("/api/auth/reset-password-form", ResetPasswordFormAsync).DisableAntiforgery().RequireRateLimiting("auth");
    }

    private static void MapLoginEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/auth/login", LoginAsync).DisableAntiforgery().RequireRateLimiting("auth");
        endpoints.MapPost("/api/auth/guest-jwt", GuestJwtLoginAsync).DisableAntiforgery().RequireRateLimiting("guest");
        endpoints.MapPost("/api/auth/guest-login", GuestLoginAsync).DisableAntiforgery().RequireRateLimiting("guest");
        endpoints.MapPost("/api/auth/cookie-login", CookieLoginAsync).DisableAntiforgery().RequireRateLimiting("auth");
        endpoints.MapPost("/api/auth/cookie-logout", CookieLogoutAsync).DisableAntiforgery().RequireRateLimiting("auth");
        endpoints.MapGet("/api/auth/status", GetStatus).RequireRateLimiting("api");
    }

    private static void MapAccountEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/account/change-password", ChangePasswordAsync).RequireAuthorization(BoardOrJwtPolicy).DisableAntiforgery().RequireRateLimiting("api");
        endpoints.MapPost("/api/account/delete", DeleteAccountAsync).RequireAuthorization(BoardOrJwtPolicy).DisableAntiforgery().RequireRateLimiting("api");
        endpoints.MapGet("/api/account/export", ExportDataAsync).RequireAuthorization(BoardOrJwtPolicy).DisableAntiforgery().RequireRateLimiting("api");
        endpoints.MapPost("/api/account/import", ImportDataAsync).RequireAuthorization(BoardOrJwtPolicy).DisableAntiforgery().RequireRateLimiting("api");
        endpoints.MapPost("/api/account/mcp-token", CreateMcpTokenAsync).RequireAuthorization(BoardOrJwtPolicy).DisableAntiforgery().RequireRateLimiting("api");
        endpoints.MapGet("/api/account/mcp-tokens", ListMcpTokensAsync).RequireAuthorization(BoardOrJwtPolicy).DisableAntiforgery().RequireRateLimiting("api");
        endpoints.MapDelete("/api/account/mcp-tokens/{id:guid}", RevokeMcpTokenAsync).RequireAuthorization(BoardOrJwtPolicy).DisableAntiforgery().RequireRateLimiting("api");
        endpoints.MapPost("/api/account/mcp-tokens/revoke-all", RevokeAllMcpTokensAsync).RequireAuthorization(BoardOrJwtPolicy).DisableAntiforgery().RequireRateLimiting("api");
    }

    // Endpoint handlers

    private static async Task<IResult> RegisterAsync(
        RegisterRequest request,
        UserManager<ApplicationUser> userManager)
    {
        var (user, createResult) = await CreateUserCoreAsync(userManager, request.Email, request.Password);
        if (user is null)
        {
            if (createResult is null)
            {
                return Results.BadRequest<IEnumerable<string>>(["Enter a valid email address."]);
            }

            return Results.BadRequest(MapRegistrationErrorsToUserFacing(createResult.Errors));
        }

        return Results.Ok(new { message = "Registration successful." });
    }

    private static async Task<IResult> RegisterFormAsync(
        HttpContext httpContext,
        UserManager<ApplicationUser> userManager)
    {
        var form = await httpContext.Request.ReadFormAsync(httpContext.RequestAborted);
        var email = form[EmailField].ToString();
        var password = form["Password"].ToString();

        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            return Results.LocalRedirect("/auth/register?error=1");
        }

        var (user, createResult) = await CreateUserCoreAsync(userManager, email, password);
        if (user is null)
        {
            var retry = createResult is null
                ? "?error=1"
                : $"?error=1&email={Uri.EscapeDataString(email)}";
            return Results.LocalRedirect($"/auth/register{retry}");
        }

        return Results.LocalRedirect("/auth/login?registered=1");
    }

    private static async Task<IResult> ForgotPasswordAsync( // NOSONAR: minimal API endpoint. The framework binds and injects the fixed parameter list.
        ForgotPasswordRequest request,
        UserManager<ApplicationUser> userManager,
        IEmailSender emailSender,
        IOptions<SitePublicOptions> site,
        IWebHostEnvironment environment,
        HttpContext httpContext,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        await SendPasswordResetAsync(
            new PasswordResetContext(
                request.Email,
                httpContext,
                site.Value,
                environment,
                userManager,
                emailSender,
                loggerFactory),
            cancellationToken);
        return Results.Ok(new { message = "If an account exists for this email, the server sent a reset link." });
    }

    private static async Task<IResult> ForgotPasswordFormAsync(
        HttpContext httpContext,
        UserManager<ApplicationUser> userManager,
        IEmailSender emailSender,
        IOptions<SitePublicOptions> site,
        IWebHostEnvironment environment,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var form = await httpContext.Request.ReadFormAsync(cancellationToken);
        var email = form[EmailField].ToString().Trim();
        if (string.IsNullOrWhiteSpace(email))
        {
            return Results.LocalRedirect("/auth/forgot-password?error=1");
        }

        await SendPasswordResetAsync(
            new PasswordResetContext(
                email,
                httpContext,
                site.Value,
                environment,
                userManager,
                emailSender,
                loggerFactory),
            cancellationToken);
        return Results.LocalRedirect("/auth/forgot-password?sent=1");
    }

    private sealed record PasswordResetContext(
        string Email,
        HttpContext HttpContext,
        SitePublicOptions Site,
        IWebHostEnvironment Environment,
        UserManager<ApplicationUser> UserManager,
        IEmailSender EmailSender,
        ILoggerFactory LoggerFactory);

    private static async Task SendPasswordResetAsync(
        PasswordResetContext context,
        CancellationToken cancellationToken)
    {
        var user = await context.UserManager.FindByEmailAsync(context.Email);
        if (user is null || string.IsNullOrWhiteSpace(user.Email))
        {
            // Same work as the real branch so unknown emails cannot be enumerated by timing.
            RunDummyPasswordCheck(context.Email);
            return;
        }

        var token = await context.UserManager.GeneratePasswordResetTokenAsync(user);
        var resetLink = BuildResetLink(context.HttpContext, context.Site, context.Environment, user.Email, token);

        try
        {
            await context.EmailSender.SendPasswordResetAsync(user.Email, resetLink, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The response must not reveal whether the address exists or whether delivery failed.
            context.LoggerFactory
                .CreateLogger("App.Web.AuthApiRoutes")
                .LogError(ex, "Failed to send a password reset email for {Email}.", user.Email);
        }
    }

    private static async Task<IResult> ResetPasswordAsync(
        ResetPasswordRequest request,
        UserManager<ApplicationUser> userManager)
    {
        var result = await ResetPasswordCoreAsync(request.Email, request.Token, request.NewPassword, userManager);
        if (!result.Succeeded)
        {
            return Results.BadRequest(new { detail = "Invalid reset link. Request a new one." });
        }

        return Results.Ok(new { message = "Password has been reset. Sign in with your new password." });
    }

    private static async Task<IResult> ResetPasswordFormAsync(
        HttpContext httpContext,
        UserManager<ApplicationUser> userManager,
        CancellationToken cancellationToken)
    {
        var form = await httpContext.Request.ReadFormAsync(cancellationToken);
        var email = form[EmailField].ToString().Trim();
        var token = form["Token"].ToString();
        var password = form["NewPassword"].ToString();

        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(token) || password.Length < 8)
        {
            return Results.LocalRedirect("/auth/reset-password?error=1");
        }

        var result = await ResetPasswordCoreAsync(email, token, password, userManager);
        if (!result.Succeeded)
        {
            return Results.LocalRedirect(
                $"/auth/reset-password?error=1&email={Uri.EscapeDataString(email)}");
        }

        return Results.LocalRedirect("/auth/login?reset=1");
    }

    private static async Task<IdentityResult> ResetPasswordCoreAsync(
        string email,
        string token,
        string newPassword,
        UserManager<ApplicationUser> userManager)
    {
        var user = await userManager.FindByEmailAsync(email);
        if (user is null)
        {
            return IdentityResult.Failed(new IdentityError { Description = "Invalid reset link." });
        }

        return await userManager.ResetPasswordAsync(user, token, newPassword);
    }

    private static string BuildResetLink(
        HttpContext httpContext,
        SitePublicOptions site,
        IWebHostEnvironment environment,
        string email,
        string token)
    {
        var query = $"email={Uri.EscapeDataString(email)}&token={Uri.EscapeDataString(token)}";

        // A deployed link must not trust the Host header that carried the reset request.
        // Development keeps the request origin so any local port works.
        var baseUrl = OAuthApiRoutes.ResolveBaseUrl(httpContext, site, environment);
        return $"{baseUrl}/auth/reset-password?{query}";
    }

    private static async Task<(ApplicationUser? User, IdentityResult? CreateResult)> CreateUserCoreAsync(
        UserManager<ApplicationUser> userManager,
        string email,
        string password)
    {
        if (!RegistrationEmailValidation.IsValid(email))
        {
            return (null, null);
        }

        var user = new ApplicationUser
        {
            UserName = email,
            Email = email
        };

        var result = await userManager.CreateAsync(user, password);
        return result.Succeeded ? (user, null) : (null, result);
    }

    private static async Task<IResult> LoginAsync(
        LoginRequest request,
        SignInManager<ApplicationUser> signInManager,
        UserManager<ApplicationUser> userManager,
        JwtTokenService jwtTokenService)
    {
        var user = await userManager.FindByEmailAsync(request.Email);
        if (user is null)
        {
            RunDummyPasswordCheck(request.Password);
            return Results.Unauthorized();
        }

        var loginResult = await signInManager.PasswordSignInAsync(
            user,
            request.Password,
            request.RememberMe,
            true);

        if (!loginResult.Succeeded)
        {
            return Results.Unauthorized();
        }

        var token = jwtTokenService.CreateToken(user);
        return Results.Ok(new LoginResponse(token, user.Email ?? string.Empty));
    }

    private static async Task<IResult> GuestJwtLoginAsync(
        DemoGuestCloneService clones,
        JwtTokenService jwtTokenService,
        CancellationToken cancellationToken)
    {
        var user = await clones.CreateAsync(cancellationToken);
        if (user is null)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        var token = jwtTokenService.CreateToken(user);
        return Results.Ok(new LoginResponse(token, user.Email ?? string.Empty));
    }

    private static async Task<IResult> GuestLoginAsync(
        HttpContext httpContext,
        SignInManager<ApplicationUser> signInManager,
        UserManager<ApplicationUser> userManager,
        DemoGuestCloneService clones)
    {
        var guestUser = await ResolveSignedInCloneAsync(httpContext, userManager, clones);
        guestUser ??= await clones.CreateAsync(httpContext.RequestAborted);
        if (guestUser is null)
        {
            return Results.LocalRedirect("/auth/login?guest=missing");
        }

        await signInManager.SignInAsync(guestUser, isPersistent: false);

        var form = httpContext.Request.HasFormContentType
            ? await httpContext.Request.ReadFormAsync(httpContext.RequestAborted)
            : null;
        var returnUrl = ExtractReturnUrl(httpContext.Request, form);
        return Results.LocalRedirect(ResolveLocalReturnUrl(returnUrl));
    }

    private static async Task<IResult> CookieLoginAsync(
        HttpContext httpContext,
        SignInManager<ApplicationUser> signInManager,
        UserManager<ApplicationUser> userManager)
    {
        var form = await httpContext.Request.ReadFormAsync(httpContext.RequestAborted);
        var email = form[EmailField].ToString();
        var password = form["Password"].ToString();
        var rememberMe = form["RememberMe"] == "true";
        var returnUrl = ExtractReturnUrl(httpContext.Request, form);

        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            return Results.LocalRedirect(BuildLoginErrorRedirect(returnUrl));
        }

        var user = await userManager.FindByEmailAsync(email);
        if (user is null)
        {
            RunDummyPasswordCheck(password);
            return Results.LocalRedirect(BuildLoginErrorRedirect(returnUrl));
        }

        var loginResult = await signInManager.PasswordSignInAsync(
            user,
            password,
            rememberMe,
            true);

        if (!loginResult.Succeeded)
        {
            return Results.LocalRedirect(BuildLoginErrorRedirect(returnUrl));
        }

        return Results.LocalRedirect(ResolveLocalReturnUrl(returnUrl));
    }

    private static string ResolveLocalReturnUrl(string? returnUrl)
    {
        if (string.IsNullOrWhiteSpace(returnUrl))
        {
            return "/";
        }

        if (returnUrl.StartsWith("~/", StringComparison.Ordinal))
        {
            return returnUrl.Length > 2 && returnUrl[2] is '/' or '\\'
                ? "/"
                : returnUrl;
        }

        return returnUrl.StartsWith('/')
            && (returnUrl.Length == 1 || returnUrl[1] is not ('/' or '\\'))
            ? returnUrl
            : "/";
    }

    private static string? ExtractReturnUrl(HttpRequest request, IFormCollection? form)
    {
        var returnUrl = form?["ReturnUrl"].ToString();
        if (string.IsNullOrWhiteSpace(returnUrl))
        {
            returnUrl = form?[ReturnUrlQueryKey].ToString();
        }
        if (string.IsNullOrWhiteSpace(returnUrl))
        {
            returnUrl = request.Query[ReturnUrlQueryKey].ToString();
        }

        return string.IsNullOrWhiteSpace(returnUrl) ? null : returnUrl;
    }

    private static string BuildLoginErrorRedirect(string? returnUrl) =>
        string.IsNullOrWhiteSpace(returnUrl)
            ? "/auth/login?error=1"
            : $"/auth/login?error=1&{ReturnUrlQueryKey}={Uri.EscapeDataString(returnUrl)}";

    private static async Task<IResult> CookieLogoutAsync(
        HttpContext context,
        SignInManager<ApplicationUser> signInManager,
        DemoGuestCloneService clones,
        ILoggerFactory loggerFactory)
    {
        var userId = AuthenticatedUserId.TryGet(context.User);
        await signInManager.SignOutAsync();
        context.Response.Cookies.Delete(ThemeCookie.Name);

        if (userId is { } id)
        {
            try
            {
                await clones.DeleteAsync(id, context.RequestAborted);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                loggerFactory.CreateLogger("AuthApiRoutes").LogWarning(
                    ex,
                    "Deleting the demo guest copy on logout failed. Cleanup will remove it later.");
            }
        }

        return Results.LocalRedirect("/");
    }

    private static IResult GetStatus(ClaimsPrincipal user)
    {
        var isAuthenticated = user.Identity?.IsAuthenticated == true;
        var email = user.FindFirst(ClaimTypes.Email)?.Value ?? user.Identity?.Name;
        return Results.Ok(new { isAuthenticated, email });
    }

    private static async Task<IResult> ChangePasswordAsync(
        CurrentUserId user,
        UserManager<ApplicationUser> userManager,
        SignInManager<ApplicationUser> signInManager,
        ChangePasswordRequest body)
    {
        var appUser = await userManager.FindByIdAsync(user.Value.ToString());
        if (appUser is null)
        {
            return Results.NotFound();
        }

        var result = await userManager.ChangePasswordAsync(appUser, body.CurrentPassword, body.NewPassword);
        if (!result.Succeeded)
        {
            var detail = string.Join(" ", result.Errors.Select(e => e.Description));
            return Results.BadRequest(new
            {
                detail = string.IsNullOrWhiteSpace(detail)
                    ? "Password change failed. Check your current password."
                    : detail
            });
        }

        await signInManager.RefreshSignInAsync(appUser);
        return Results.NoContent();
    }

    private static async Task<IResult> ExportDataAsync(
        CurrentUserId user,
        UserDataExportService exportService,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await exportService.BuildAsync(user.Value, cancellationToken));
        }
        catch (UserDataExportTooLargeException ex)
        {
            return Results.Text(
                JsonSerializer.Serialize(new { detail = ex.Message }),
                "application/json",
                statusCode: StatusCodes.Status413PayloadTooLarge);
        }
    }

    private static async Task<IResult> ImportDataAsync(
        CurrentUserId user,
        UserDataExportDto payload,
        UserDataImportService importService,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await importService.ImportAsync(user.Value, payload, cancellationToken));
        }
        catch (UserDataImportValidationException ex)
        {
            return Results.BadRequest(new { detail = ex.Message });
        }
    }

    private static async Task<IResult> DeleteAccountAsync(
        CurrentUserId user,
        DeleteAccountRequest request,
        UserManager<ApplicationUser> userManager,
        SignInManager<ApplicationUser> signInManager)
    {
        var appUser = await userManager.FindByIdAsync(user.Value.ToString());
        if (appUser is null)
        {
            return Results.NotFound();
        }

        if (!await userManager.CheckPasswordAsync(appUser, request.Password))
        {
            return Results.BadRequest(new { detail = "Current password is incorrect." });
        }

        var result = await userManager.DeleteAsync(appUser);
        if (!result.Succeeded)
        {
            return Results.BadRequest(new { detail = "Account could not be deleted. Try again." });
        }

        await signInManager.SignOutAsync();
        return Results.NoContent();
    }

    private static async Task<IResult> CreateMcpTokenAsync(
        CurrentUserId user,
        UserManager<ApplicationUser> userManager,
        JwtTokenService jwt,
        ApplicationDbContext db,
        HttpContext httpContext,
        IOptions<SitePublicOptions> site,
        IWebHostEnvironment environment,
        CreateMcpTokenRequest? request,
        CancellationToken cancellationToken)
    {
        var appUser = await userManager.FindByIdAsync(user.Value.ToString());
        if (appUser is null)
        {
            return Results.NotFound();
        }

        var days = Math.Clamp(request?.Days ?? 90, 1, 365);
        var label = NormalizeMcpLabel(request?.Label);
        var scope = McpTokenScopes.Normalize(request?.Scope);
        var lifetime = TimeSpan.FromDays(days);
        var now = DateTimeOffset.UtcNow;
        var row = new McpTokenEntity
        {
            Id = Guid.NewGuid(),
            UserId = user.Value,
            Label = label,
            Scope = scope,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.Add(lifetime),
        };
        db.McpTokens.Add(row);
        await db.SaveChangesAsync(cancellationToken);

        var token = jwt.CreateToken(appUser, lifetime, row.Id, scope);
        var expiresAtUtc = DateTime.UtcNow.Add(lifetime);
        var baseUrl = OAuthApiRoutes.ResolveBaseUrl(httpContext, site.Value, environment);
        var endpoint = $"{baseUrl}/mcp";

        return Results.Ok(new CreateMcpTokenResponse(
            Token: token,
            ExpiresAtUtc: expiresAtUtc,
            Endpoint: endpoint,
            Days: days,
            Id: row.Id,
            Label: label,
            Scope: scope));
    }

    private static async Task<IResult> ListMcpTokensAsync(
        CurrentUserId user,
        ApplicationDbContext db,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        await db.McpTokens
            .Where(t => t.UserId == user.Value && t.ExpiresAtUtc <= now)
            .ExecuteDeleteAsync(cancellationToken);

        var rows = await db.McpTokens
            .AsNoTracking()
            .Where(t => t.UserId == user.Value)
            .OrderByDescending(t => t.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        var infos = rows
            .Select(t => new McpTokenInfo(
                t.Id,
                t.Label,
                t.CreatedAtUtc.UtcDateTime,
                t.ExpiresAtUtc.UtcDateTime,
                t.RevokedAtUtc.HasValue ? t.RevokedAtUtc.Value.UtcDateTime : null,
                t.LastUsedAtUtc.HasValue ? t.LastUsedAtUtc.Value.UtcDateTime : null,
                t.Scope ?? McpTokenScopes.Full))
            .ToList();

        return Results.Ok(infos);
    }

    private static async Task<IResult> RevokeMcpTokenAsync(
        CurrentUserId user,
        Guid id,
        ApplicationDbContext db,
        CancellationToken cancellationToken)
    {
        var row = await db.McpTokens
            .FirstOrDefaultAsync(t => t.Id == id && t.UserId == user.Value, cancellationToken);
        if (row is null)
        {
            return Results.NotFound();
        }

        if (row.RevokedAtUtc is null)
        {
            row.RevokedAtUtc = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
        }

        return Results.NoContent();
    }

    private static async Task<IResult> RevokeAllMcpTokensAsync(
        CurrentUserId user,
        ApplicationDbContext db,
        CancellationToken cancellationToken)
    {
        await db.McpTokens
            .Where(t => t.UserId == user.Value && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(t => t.RevokedAtUtc, DateTimeOffset.UtcNow),
                cancellationToken);

        return Results.NoContent();
    }

    private static string NormalizeMcpLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return "MCP token";
        }

        return label.Trim()[..Math.Min(100, label.Trim().Length)];
    }

    // Helpers

    private static readonly PasswordHasher<ApplicationUser> DummyHasher = new();

    private static readonly string DummyPasswordHash = DummyHasher.HashPassword(
        new ApplicationUser(),
        "timing-equalizer-dummy-password");

    /// <summary>
    ///     Runs a password hash verification against a fixed dummy hash so the unknown user
    ///     branch takes the same time as a real password check, preventing account enumeration
    ///     by response timing.
    /// </summary>
    private static void RunDummyPasswordCheck(string password)
    {
        DummyHasher.VerifyHashedPassword(new ApplicationUser(), DummyPasswordHash, password);
    }

    private static List<string> MapRegistrationErrorsToUserFacing(IEnumerable<IdentityError> errors) =>
        [.. errors.Select(static e => e.Code switch
        {
            "DuplicateUserName" or "DuplicateEmail" => "This email is already registered.",
            "InvalidUserName" or "InvalidEmail" => "Enter a valid email address.",
            _ => (e.Description ?? "Registration could not be completed.").Replace(
                "Username", EmailField, StringComparison.OrdinalIgnoreCase)
        })];

    private static async Task<ApplicationUser?> ResolveSignedInCloneAsync(
        HttpContext httpContext,
        UserManager<ApplicationUser> userManager,
        DemoGuestCloneService clones)
    {
        if (httpContext.User.Identity?.IsAuthenticated != true
            || AuthenticatedUserId.TryGet(httpContext.User) is not { } userId)
        {
            return null;
        }

        var user = await userManager.FindByIdAsync(userId.ToString());
        if (user is null || !await clones.IsCloneAsync(userId, httpContext.RequestAborted))
        {
            return null;
        }

        return user;
    }
}
