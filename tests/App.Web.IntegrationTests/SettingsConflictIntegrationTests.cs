using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using FluentAssertions;

using Microsoft.AspNetCore.Mvc.Testing;

namespace App.Web.IntegrationTests;

/// <summary>
///     Settings writes carry the version they started from. A stale If-Match gets the
///     current document back with 409 so the client can merge, and the retry succeeds.
/// </summary>
[Collection(nameof(IntegrationCollection))]
public sealed class SettingsConflictIntegrationTests(PostgresWebAppFactory factory)
{
    private const string PreferencesPath = "/api/settings/preferences";
    private const string NotificationsPath = "/api/settings/notifications";

    [Fact]
    public async Task Stale_Preferences_Put_Returns_The_Current_Document_And_Retry_Succeeds()
    {
        var (client, token) = await RegisterAsync();

        var first = await GetSettingsAsync<UserPreferences>(client, token, PreferencesPath);
        first.Version.Should().NotBeNullOrEmpty();

        var staleVersion = first.Version;
        var other = UserPreferences.CreateDefault();
        other.DateFormat = "yyyy-MM-dd";
        var otherSaved = await PutSettingsAsync(client, token, PreferencesPath, other, staleVersion);

        // The first device still holds the old version. The server rejects it.
        var local = UserPreferences.CreateDefault();
        local.Theme = AppTheme.Dark;
        local.DateFormat = "dd.MM.yyyy";
        using var conflictRequest = BuildSettingsRequest(PreferencesPath, local, staleVersion);
        conflictRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var conflict = await client.SendAsync(conflictRequest);
        conflict.StatusCode.Should().Be(HttpStatusCode.Conflict);
        conflict.Headers.ETag.Should().NotBeNull();
        var conflictTag = conflict.Headers.ETag?.Tag.Trim('"');
        conflictTag.Should().Be(otherSaved.Version);

        var server = await conflict.Content.ReadFromJsonAsync<UserPreferences>(JsonDefaults.Api)
            ?? throw new InvalidOperationException("Empty conflict response.");
        server.DateFormat.Should().Be("yyyy-MM-dd");

        // Both the server-only date format change and the local-only theme change survive the merge.
        server.Theme = local.Theme;
        server.DateFormat = local.DateFormat;
        var retried = await PutSettingsAsync(client, token, PreferencesPath, server, otherSaved.Version);
        retried.Version.Should().NotBe(otherSaved.Version);

        var final = await GetSettingsAsync<UserPreferences>(client, token, PreferencesPath);
        final.Value.Theme.Should().Be(AppTheme.Dark);
        final.Value.DateFormat.Should().Be("dd.MM.yyyy");
        final.Version.Should().Be(retried.Version);
    }

    [Fact]
    public async Task Stale_Notification_Put_Returns_The_Current_Document()
    {
        var (client, token) = await RegisterAsync();
        var first = await GetSettingsAsync<NotificationSettings>(client, token, NotificationsPath);

        var other = NotificationSettings.CreateDefault();
        other.QuietHoursEnabled = true;
        var otherSaved = await PutSettingsAsync(client, token, NotificationsPath, other, first.Version);

        var local = NotificationSettings.CreateDefault();
        local.ShowSuccessToasts = false;
        using var conflictRequest = BuildSettingsRequest(NotificationsPath, local, first.Version);
        conflictRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var conflict = await client.SendAsync(conflictRequest);
        conflict.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var conflictTag = conflict.Headers.ETag?.Tag.Trim('"');
        conflictTag.Should().Be(otherSaved.Version);

        var server = await conflict.Content.ReadFromJsonAsync<NotificationSettings>(JsonDefaults.Api)
            ?? throw new InvalidOperationException("Empty conflict response.");
        server.QuietHoursEnabled.Should().BeTrue();
        server.ShowSuccessToasts = local.ShowSuccessToasts;
        server.QuietHoursEndUtc = TimeSpan.FromHours(7);
        var retried = await PutSettingsAsync(client, token, NotificationsPath, server, otherSaved.Version);
        retried.Version.Should().NotBe(otherSaved.Version);

        var final = await GetSettingsAsync<NotificationSettings>(client, token, NotificationsPath);
        final.Value.QuietHoursEnabled.Should().BeTrue();
        final.Value.ShowSuccessToasts.Should().BeFalse();
        final.Value.QuietHoursEndUtc.Should().Be(TimeSpan.FromHours(7));
    }

    [Fact]
    public async Task Put_Without_If_Match_Still_Writes_For_Legacy_Clients()
    {
        var (client, token) = await RegisterAsync();
        var preferences = UserPreferences.CreateDefault();
        preferences.DateFormat = "yyyy.MM.dd";

        var saved = await PutSettingsAsync(client, token, PreferencesPath, preferences, version: null);

        saved.Version.Should().NotBeNullOrEmpty();
        (await GetSettingsAsync<UserPreferences>(client, token, PreferencesPath)).Value.DateFormat.Should().Be("yyyy.MM.dd");
    }

    private static async Task<(T Value, string Version)> GetSettingsAsync<T>(
        HttpClient client,
        string token,
        string path)
        where T : class
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var value = await response.Content.ReadFromJsonAsync<T>(JsonDefaults.Api)
            ?? throw new InvalidOperationException($"Empty {typeof(T).Name} response.");
        var etag = response.Headers.ETag ?? throw new InvalidOperationException("Missing ETag.");
        return (value, etag.Tag.Trim('"'));
    }

    private static async Task<(T Value, string Version)> PutSettingsAsync<T>(
        HttpClient client,
        string token,
        string path,
        T value,
        string? version)
        where T : class
    {
        using var request = BuildSettingsRequest(path, value, version);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var saved = await response.Content.ReadFromJsonAsync<T>(JsonDefaults.Api)
            ?? throw new InvalidOperationException($"Empty {typeof(T).Name} response.");
        var etag = response.Headers.ETag ?? throw new InvalidOperationException("Missing ETag.");
        return (saved, etag.Tag.Trim('"'));
    }

    private static HttpRequestMessage BuildSettingsRequest<T>(string path, T value, string? version)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, path)
        {
            Content = JsonContent.Create(value, options: JsonDefaults.Api)
        };
        if (!string.IsNullOrEmpty(version))
        {
            request.Headers.TryAddWithoutValidation("If-Match", "\"" + version + "\"");
        }

        return request;
    }

    private async Task<(HttpClient Client, string Token)> RegisterAsync()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var suffix = Guid.NewGuid().ToString("N");
        var email = $"settings-{suffix}@integration.test";
        const string password = "TestUser1!Aa";

        (await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(email, password)))
            .EnsureSuccessStatusCode();
        var login = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(email, password, RememberMe: false));
        login.EnsureSuccessStatusCode();
        var data = await login.Content.ReadFromJsonAsync<LoginResponse>(JsonDefaults.Api)
            ?? throw new InvalidOperationException("Empty login response.");
        return (client, data.AccessToken);
    }
}
