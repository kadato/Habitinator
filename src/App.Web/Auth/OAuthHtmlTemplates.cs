using System.Text.Encodings.Web;

using App.Shared.RCL.Models;

namespace App.Web.Auth;

internal static class OAuthHtmlTemplates
{
    internal const string ScopeParam = "scope";
    private const string AuthorizeTitleKey = "Authorize {0}";

    internal static string DeviceEntryHtml() =>
        WrapDevicePage(
            Loc.System["Connect device"],
            "22rem",
            $"""
            <h1>{Loc.System["Connect your terminal agent"]}</h1>
            <p>{Loc.System["Enter the code shown by your agent:"]}</p>
            <form method="get" action="/oauth/device">
            <input name="code" autocomplete="off" placeholder="XXXX-XXXX" style="font-size:1.5rem;text-align:center;width:100%;padding:0.5rem;" />
            <div style="margin-top:1rem;"><button type="submit" style="font-size:1rem;padding:0.6rem 1.5rem;">{Loc.System["Continue"]}</button></div>
            </form>
            """);

    internal static string RenderDeviceConsentHtml(OAuthDeviceAuthorization authorization, string userName)
    {
        var encoder = HtmlEncoder.Default;
        var safeClient = encoder.Encode(authorization.ClientName);
        var safeUser = encoder.Encode(userName);
        var safeScope = encoder.Encode(authorization.Scope);
        var safeCode = encoder.Encode(authorization.UserCode);
        var scopeDesc = DescribeScope(authorization.Scope);
        return WrapDevicePage(
            Loc.System[AuthorizeTitleKey, safeClient],
            "24rem",
            $$"""
            <h1>{{Loc.System[AuthorizeTitleKey, safeClient]}}</h1>
            <p>{{Loc.System["Signed in as <strong>{0}</strong>.", safeUser]}}</p>
            <p><strong>{{Loc.System["Scope: {0}", safeScope]}}</strong><br />{{scopeDesc}}</p>
            <form method="post" action="/oauth/device/approve">
            <input type="hidden" name="user_code" value="{{safeCode}}" />
            <button type="submit" name="action" value="deny" style="font-size:1rem;padding:0.6rem 1.2rem;">{{Loc.System["Deny"]}}</button>
            <button type="submit" name="action" value="approve" style="font-size:1rem;padding:0.6rem 1.2rem;">{{Loc.System["Allow Access"]}}</button>
            </form>
            """);
    }

    internal static string RenderDeviceMessageHtml(string title, string body)
    {
        var encoder = HtmlEncoder.Default;
        var safeTitle = encoder.Encode(title);
        return WrapDevicePage(
            safeTitle,
            "24rem",
            $"<h1>{safeTitle}</h1><p>{encoder.Encode(body)}</p>");
    }

    internal static string RenderConsentHtml(
        string clientName,
        string clientId,
        string redirectUri,
        string scope,
        string? state,
        string codeChallenge,
        string userName,
        string? switchAccountUrl = null)
    {
        var encoder = HtmlEncoder.Default;
        var safeClient = encoder.Encode(clientName);
        var safeUser = encoder.Encode(userName);
        var safeScope = encoder.Encode(scope);
        var safeRedirect = encoder.Encode(redirectUri);
        var safeClientId = encoder.Encode(clientId);
        var safeState = encoder.Encode(state ?? string.Empty);
        var safeChallenge = encoder.Encode(codeChallenge);
        var safeSwitchUrl = string.IsNullOrWhiteSpace(switchAccountUrl) ? null : encoder.Encode(switchAccountUrl);
        var scopeDesc = DescribeScope(scope);
        var fullSelected = scope == McpTokenScopes.Full ? " selected" : string.Empty;
        var trackingSelected = scope == McpTokenScopes.TrackingOnly ? " selected" : string.Empty;
        var readSelected = scope == McpTokenScopes.ReadOnly ? " selected" : string.Empty;
        var switchLinkHtml = safeSwitchUrl is null
            ? string.Empty
            : $" <a href=\"{safeSwitchUrl}\" class=\"switch-link\">{Loc.System["Switch account"]}</a>";

        return $$"""
        <!DOCTYPE html>
        <html lang="{{AppCulture.CurrentLanguage}}">
        <head>
            <meta charset="utf-8" />
            <meta name="viewport" content="width=device-width, initial-scale=1.0" />
            <title>{{Loc.System[AuthorizeTitleKey, safeClient]}} - Habitinator</title>
            <style>
                :root {
                    --bg: #0f172a;
                    --card-bg: #1e293b;
                    --text: #f8fafc;
                    --text-secondary: #94a3b8;
                    --primary: #3b82f6;
                    --primary-hover: #2563eb;
                    --border: #334155;
                    --btn-cancel: #475569;
                }
                @media (prefers-color-scheme: light) {
                    :root {
                        --bg: #f8fafc;
                        --card-bg: #ffffff;
                        --text: #0f172a;
                        --text-secondary: #64748b;
                        --primary: #2563eb;
                        --primary-hover: #1d4ed8;
                        --border: #e2e8f0;
                        --btn-cancel: #e2e8f0;
                    }
                }
                body {
                    margin: 0;
                    padding: 0;
                    min-height: 100vh;
                    background-color: var(--bg);
                    color: var(--text);
                    font-family: system-ui, -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif;
                    display: flex;
                    align-items: center;
                    justify-content: center;
                }
                .card {
                    background-color: var(--card-bg);
                    border: 1px solid var(--border);
                    border-radius: 1rem;
                    padding: 2rem;
                    max-width: 26rem;
                    width: 90%;
                    box-shadow: 0 10px 25px -5px rgba(0, 0, 0, 0.2);
                }
                .header {
                    text-align: center;
                    margin-bottom: 1.5rem;
                }
                .badge {
                    display: inline-block;
                    padding: 0.25rem 0.75rem;
                    background: rgba(59, 130, 246, 0.15);
                    color: var(--primary);
                    border-radius: 6px;
                    font-size: 0.8125rem;
                    font-weight: 600;
                    margin-bottom: 0.75rem;
                }
                h1 {
                    font-size: 1.35rem;
                    margin: 0 0 0.5rem 0;
                }
                p {
                    color: var(--text-secondary);
                    font-size: 0.9375rem;
                    line-height: 1.45;
                    margin: 0 0 1.25rem 0;
                }
                .permissions {
                    background: rgba(0, 0, 0, 0.05);
                    border: 1px solid var(--border);
                    border-radius: 0.5rem;
                    padding: 1rem;
                    margin-bottom: 1.5rem;
                    font-size: 0.875rem;
                }
                .permissions strong {
                    color: var(--text);
                    display: block;
                    margin-bottom: 0.25rem;
                }
                .scope-label {
                    display: block;
                    font-size: 0.8125rem;
                    font-weight: 600;
                    color: var(--text);
                    margin: 0.75rem 0 0.35rem 0;
                }
                .scope-select {
                    width: 100%;
                    padding: 0.5rem 0.65rem;
                    border-radius: 0.45rem;
                    border: 1px solid var(--border);
                    background: var(--card-bg);
                    color: var(--text);
                    font-family: inherit;
                    font-size: 0.875rem;
                }
                .switch-link {
                    color: var(--primary);
                    font-weight: 600;
                    text-decoration: none;
                    margin-left: 0.25rem;
                }
                .switch-link:hover {
                    text-decoration: underline;
                }
                .actions {
                    display: flex;
                    gap: 0.75rem;
                }
                button {
                    flex: 1;
                    padding: 0.75rem 1rem;
                    font-size: 0.9375rem;
                    font-weight: 600;
                    border-radius: 0.5rem;
                    border: none;
                    cursor: pointer;
                    transition: background 0.15s ease;
                }
                .btn-primary {
                    background-color: var(--primary);
                    color: #ffffff;
                }
                .btn-primary:hover {
                    background-color: var(--primary-hover);
                }
                .btn-cancel {
                    background-color: transparent;
                    color: var(--text-secondary);
                    border: 1px solid var(--border);
                }
                .btn-cancel:hover {
                    background-color: rgba(0, 0, 0, 0.05);
                }
            </style>
        </head>
        <body>
            <div class="card">
                <div class="header">
                    <span class="badge">{{Loc.System["Habitinator AI Access"]}}</span>
                    <h1>{{Loc.System[AuthorizeTitleKey, safeClient]}}</h1>
                    <p>{{Loc.System["Signed in as <strong>{0}</strong>.", safeUser]}}{{switchLinkHtml}}</p>
                </div>
                <form method="post" action="/oauth/authorize">
                    <div class="permissions">
                        <strong>{{Loc.System["Requested Scope: {0}", safeScope]}}</strong>
                        <div>{{scopeDesc}}</div>
                        <label for="scope-select" class="scope-label">{{Loc.System["Granted permission"]}}</label>
                        <select id="scope-select" name="{{ScopeParam}}" class="scope-select">
                            <option value="{{McpTokenScopes.Full}}"{{fullSelected}}>{{McpTokenScopes.Full}}, {{Loc.System["Full access"]}}</option>
                            <option value="{{McpTokenScopes.TrackingOnly}}"{{trackingSelected}}>{{McpTokenScopes.TrackingOnly}}, {{Loc.System["Tracking only"]}}</option>
                            <option value="{{McpTokenScopes.ReadOnly}}"{{readSelected}}>{{McpTokenScopes.ReadOnly}}, {{Loc.System["Read only"]}}</option>
                        </select>
                    </div>
                    <input type="hidden" name="client_id" value="{{safeClientId}}" />
                    <input type="hidden" name="redirect_uri" value="{{safeRedirect}}" />
                    <input type="hidden" name="state" value="{{safeState}}" />
                    <input type="hidden" name="code_challenge" value="{{safeChallenge}}" />
                    <div class="actions">
                        <button type="submit" name="action" value="deny" class="btn-cancel">{{Loc.System["Deny"]}}</button>
                        <button type="submit" name="action" value="approve" class="btn-primary">{{Loc.System["Allow Access"]}}</button>
                    </div>
                </form>
            </div>
        </body>
        </html>
        """;
    }

    private static string DescribeScope(string scope) => scope switch
    {
        McpTokenScopes.TrackingOnly => Loc.System["Complete habits and dailies, track timer sessions, and read board summaries."],
        McpTokenScopes.ReadOnly => Loc.System["Read habits, dailies, todos, streaks, and board summaries."],
        _ => Loc.System["Full access to create, edit, reorder, track, and manage your boards."]
    };

    private static string WrapDevicePage(string title, string maxWidth, string bodyHtml) =>
        $$"""
        <!DOCTYPE html>
        <html lang="{{AppCulture.CurrentLanguage}}">
        <head>
            <meta charset="utf-8" />
            <meta name="viewport" content="width=device-width, initial-scale=1.0" />
            <title>{{title}} - Habitinator</title>
            <style>
                :root { --bg: #0f172a; --card-bg: #1e293b; --text: #f8fafc; --text-secondary: #94a3b8; --primary: #3b82f6; --border: #334155; }
                @media (prefers-color-scheme: light) {
                    :root { --bg: #f8fafc; --card-bg: #ffffff; --text: #0f172a; --text-secondary: #64748b; --primary: #2563eb; --border: #e2e8f0; }
                }
                body { margin: 0; padding: 1rem; min-height: 100vh; box-sizing: border-box; background: var(--bg); color: var(--text); font-family: system-ui, -apple-system, sans-serif; display: flex; align-items: center; justify-content: center; }
                .device-card { background: var(--card-bg); border: 1px solid var(--border); border-radius: 1rem; padding: 1.75rem; max-width: {{maxWidth}}; width: 100%; box-sizing: border-box; text-align: center; box-shadow: 0 10px 25px -5px rgba(0,0,0,0.2); }
                h1 { font-size: 1.3rem; margin: 0 0 0.75rem 0; }
                p { color: var(--text-secondary); font-size: 0.9375rem; line-height: 1.45; margin: 0 0 1rem 0; }
                input { box-sizing: border-box; border-radius: 0.5rem; border: 1px solid var(--border); background: var(--bg); color: var(--text); }
                button { border-radius: 0.5rem; border: 1px solid var(--border); cursor: pointer; font-weight: 600; background: var(--primary); color: #fff; }
                button[value="deny"] { background: transparent; color: var(--text-secondary); margin-right: 0.5rem; }
            </style>
        </head>
        <body>
            <div class="device-card">
                {{bodyHtml}}
            </div>
        </body>
        </html>
        """;
}
