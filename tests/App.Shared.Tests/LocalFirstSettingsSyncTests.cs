using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Remote;

using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

namespace App.Shared.Tests;

/// <summary>
///     Settings writes are local-first and merge field by field when the server version changed
///     since the local copy was read.
/// </summary>
public sealed class LocalFirstSettingsSyncTests
{
    private const string UserEmail = "settings@test.local";
    private const string PreferencesKey = "user_preferences_v1_" + UserEmail;
    private const string NotificationsKey = "notification_settings_v1_" + UserEmail;

    [Fact]
    public async Task First_Save_Sends_No_Precondition_And_Stores_The_Returned_Version()
    {
        var store = new MemoryLocalSettingsStore();
        var handler = new SettingsHandler<UserPreferences>(UserPreferences.CreateDefault());
        using var service = CreatePreferencesService(store, handler);

        var prefs = UserPreferences.CreateDefault();
        prefs.DateFormat = "yyyy.MM.dd";
        await service.SaveAsync(prefs);
        await service.FlushPendingAsync();

        handler.IfMatchHeaders.Should().ContainSingle().Which.Should().BeNull();
        handler.Document.DateFormat.Should().Be("yyyy.MM.dd");
        store.Read(PreferencesKey + "_pending_v2").Should().BeNullOrEmpty();
        store.Read(PreferencesKey + "_version").Should().Be(handler.Version);
        store.Read(PreferencesKey + "_base").Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Conflict_Merges_Fields_Only_One_Side_Changed()
    {
        var store = new MemoryLocalSettingsStore();
        var first = UserPreferences.CreateDefault();
        first.Theme = AppTheme.Light;
        first.DateFormat = "A";
        var handler = new SettingsHandler<UserPreferences>(first);
        using var service = CreatePreferencesService(store, handler);

        await service.SaveAsync(first);
        await service.FlushPendingAsync();
        var versionOne = handler.Version;

        // Another device changes the date format.
        var server = UserPreferences.CreateDefault();
        server.Theme = AppTheme.Light;
        server.DateFormat = "B";
        handler.Document = server;
        handler.Version = Guid.NewGuid().ToString("D");
        var versionTwo = handler.Version;

        // This device changes the theme, based on the old document.
        var local = UserPreferences.CreateDefault();
        local.Theme = AppTheme.Dark;
        local.DateFormat = "A";
        await service.SaveAsync(local);
        await service.FlushPendingAsync();

        handler.IfMatchHeaders.Should().HaveCount(3);
        handler.IfMatchHeaders[1].Should().Be(versionOne);
        handler.IfMatchHeaders[2].Should().Be(versionTwo);
        handler.Document.Theme.Should().Be(AppTheme.Dark);
        handler.Document.DateFormat.Should().Be("B");

        (await service.GetAsync()).Theme.Should().Be(AppTheme.Dark);
        store.Read(PreferencesKey + "_pending_v2").Should().BeNullOrEmpty();
    }

    [Fact]
    public async Task Conflict_On_The_Same_Field_Keeps_The_Local_Write()
    {
        var store = new MemoryLocalSettingsStore();
        var first = UserPreferences.CreateDefault();
        first.DateFormat = "A";
        var handler = new SettingsHandler<UserPreferences>(first);
        using var service = CreatePreferencesService(store, handler);

        await service.SaveAsync(first);
        await service.FlushPendingAsync();

        var server = UserPreferences.CreateDefault();
        server.DateFormat = "B";
        handler.Document = server;
        handler.Version = Guid.NewGuid().ToString("D");

        var local = UserPreferences.CreateDefault();
        local.DateFormat = "C";
        await service.SaveAsync(local);
        await service.FlushPendingAsync();

        handler.Document.DateFormat.Should().Be("C");
    }

    [Fact]
    public async Task Conflict_Merges_Nested_Ai_Preferences()
    {
        var store = new MemoryLocalSettingsStore();
        var first = UserPreferences.CreateDefault();
        first.Ai.Model = "model-one";
        first.Ai.CustomInstructions = "local";
        first.Theme = AppTheme.Light;
        var handler = new SettingsHandler<UserPreferences>(first);
        using var service = CreatePreferencesService(store, handler);

        await service.SaveAsync(first);
        await service.FlushPendingAsync();

        var server = UserPreferences.CreateDefault();
        server.Ai.Model = "model-one";
        server.Ai.CustomInstructions = "server";
        server.Theme = AppTheme.Light;
        server.DateFormat = "yyyy-MM-dd";
        handler.Document = server;
        handler.Version = Guid.NewGuid().ToString("D");

        var local = UserPreferences.CreateDefault();
        local.Ai.Model = "model-two";
        local.Ai.CustomInstructions = "local";
        local.Theme = AppTheme.Light;
        await service.SaveAsync(local);
        await service.FlushPendingAsync();

        handler.Document.Ai.Model.Should().Be("model-two");
        handler.Document.Ai.CustomInstructions.Should().Be("server");
        handler.Document.DateFormat.Should().Be("yyyy-MM-dd");
    }

    [Fact]
    public async Task Conflict_Merges_Notification_Settings()
    {
        var store = new MemoryLocalSettingsStore();
        var first = NotificationSettings.CreateDefault();
        var handler = new SettingsHandler<NotificationSettings>(first);
        using var service = CreateNotificationsService(store, handler);

        await service.SaveAsync(first);
        await service.FlushPendingAsync();

        var server = NotificationSettings.CreateDefault();
        server.QuietHoursEnabled = true;
        handler.Document = server;
        handler.Version = Guid.NewGuid().ToString("D");

        var local = NotificationSettings.CreateDefault();
        local.ShowSuccessToasts = false;
        await service.SaveAsync(local);
        await service.FlushPendingAsync();

        handler.Document.QuietHoursEnabled.Should().BeTrue();
        handler.Document.ShowSuccessToasts.Should().BeFalse();
        store.Read(NotificationsKey + "_pending_v2").Should().BeNullOrEmpty();
    }

    [Fact]
    public async Task Legacy_Pending_Write_Is_Sent_Without_A_Precondition()
    {
        var store = new MemoryLocalSettingsStore();
        var handler = new SettingsHandler<UserPreferences>(UserPreferences.CreateDefault());
        using var service = CreatePreferencesService(store, handler);

        var legacy = UserPreferences.CreateDefault();
        legacy.DateFormat = "legacy";
        store.Write(PreferencesKey + "_pending", UserPreferencesJson.Serialize(legacy));

        await service.FlushPendingAsync();

        handler.IfMatchHeaders.Should().ContainSingle().Which.Should().BeNull();
        handler.Document.DateFormat.Should().Be("legacy");
        store.Read(PreferencesKey + "_pending").Should().BeNullOrEmpty();
    }

    [Fact]
    public async Task Failed_Write_Keeps_The_Pending_Envelope()
    {
        var store = new MemoryLocalSettingsStore();
        var handler = new SettingsHandler<UserPreferences>(UserPreferences.CreateDefault())
        {
            FailPuts = true
        };
        using var service = CreatePreferencesService(store, handler);

        var prefs = UserPreferences.CreateDefault();
        prefs.DateFormat = "offline";
        await service.SaveAsync(prefs);
        await service.FlushPendingAsync();

        store.Read(PreferencesKey + "_pending_v2").Should().NotBeNullOrEmpty();
        service.HasPending().Should().BeTrue();
    }

    [Fact]
    public async Task Remote_Copy_Loads_When_The_Device_Has_No_Local_Copy()
    {
        var store = new MemoryLocalSettingsStore();
        var server = UserPreferences.CreateDefault();
        server.Theme = AppTheme.Dark;
        var handler = new SettingsHandler<UserPreferences>(server);
        using var service = CreatePreferencesService(store, handler);

        var loaded = await service.GetAsync();

        loaded.Theme.Should().Be(AppTheme.Dark);
        var local = UserPreferencesJson.DeserializeOrDefault(store.Read(PreferencesKey));
        local.Theme.Should().Be(AppTheme.Dark);
    }

    [Fact]
    public async Task Waiting_Read_Notifies_Listeners_When_It_Applies_The_Server_Copy()
    {
        var store = new MemoryLocalSettingsStore();
        var server = UserPreferences.CreateDefault();
        server.Theme = AppTheme.Dark;
        var handler = new SettingsHandler<UserPreferences>(server);
        using var service = CreatePreferencesService(store, handler);

        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Changed += (_, _) => changed.TrySetResult();

        // A caller that already returned the defaults waits for Changed.
        (await service.GetAsync()).Theme.Should().Be(AppTheme.Dark);

        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Background_Refresh_Notifies_Listeners_When_It_Applies_A_Server_Change()
    {
        var store = new MemoryLocalSettingsStore();
        store.Write(PreferencesKey, UserPreferencesJson.Serialize(UserPreferences.CreateDefault()));

        var server = UserPreferences.CreateDefault();
        server.Theme = AppTheme.Dark;
        var handler = new SettingsHandler<UserPreferences>(server);
        using var service = CreatePreferencesService(store, handler);

        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Changed += (_, _) => changed.TrySetResult();

        (await service.GetAsync()).Theme.Should().Be(AppTheme.System);

        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        (await service.GetAsync()).Theme.Should().Be(AppTheme.Dark);
    }

    [Fact]
    public async Task Fast_Read_Returns_Defaults_Immediately_And_Refreshes_In_Background()
    {
        var store = new MemoryLocalSettingsStore();
        var server = UserPreferences.CreateDefault();
        server.Theme = AppTheme.Dark;
        var handler = new SettingsHandler<UserPreferences>(server);
        using var service = CreatePreferencesService(store, handler);

        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Changed += (_, _) => changed.TrySetResult();

        var fast = await service.GetFastAsync();
        fast.Theme.Should().Be(AppTheme.System);

        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        (await service.GetFastAsync()).Theme.Should().Be(AppTheme.Dark);
    }

    private static LocalFirstUserPreferencesService CreatePreferencesService(
        ILocalSettingsStore store,
        HttpMessageHandler handler) =>
        new(
            new StubHttpClientFactory(handler),
            new FakeSessionProvider(),
            store,
            NullLogger<LocalFirstUserPreferencesService>.Instance);

    private static RemoteNotificationSettingsService CreateNotificationsService(
        ILocalSettingsStore store,
        HttpMessageHandler handler) =>
        new(
            new StubHttpClientFactory(handler),
            new FakeSessionProvider(),
            store,
            NullLogger<RemoteNotificationSettingsService>.Instance);

    private sealed class FakeSessionProvider : IClientSessionProvider
    {
        public bool IsLoggedIn => true;

        public string? Email => UserEmail;

#pragma warning disable CS0067 // The test never changes the session.
        public event EventHandler? Changed;
#pragma warning restore CS0067
    }

    private sealed class MemoryLocalSettingsStore : ILocalSettingsStore
    {
        private readonly ConcurrentDictionary<string, string> _values = [];

        public string? Read(string key, string? defaultValue = null) =>
            _values.TryGetValue(key, out var value) ? value : defaultValue;

        public void Write(string key, string value) => _values[key] = value;
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(handler) { BaseAddress = new Uri("https://test.local/") };
    }

    private sealed class SettingsHandler<T>(T initial) : HttpMessageHandler
        where T : class
    {
        public T Document { get; set; } = initial;

        public string Version { get; set; } = Guid.NewGuid().ToString("D");

        public bool FailPuts { get; set; }

        public List<string?> IfMatchHeaders { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
            {
                return BuildResponse(Document, HttpStatusCode.OK);
            }

            var ifMatch = ReadIfMatch(request);
            IfMatchHeaders.Add(ifMatch);
            if (FailPuts)
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }

            if (ifMatch is not null && !string.Equals(ifMatch, Version, StringComparison.Ordinal))
            {
                return BuildResponse(Document, HttpStatusCode.Conflict);
            }

            var body = await request.Content!.ReadFromJsonAsync(SharedJson.Info<T>(), cancellationToken)
                       ?? throw new InvalidOperationException("Empty settings request.");
            Document = body;
            Version = Guid.NewGuid().ToString("D");
            return BuildResponse(Document, HttpStatusCode.OK);
        }

        private HttpResponseMessage BuildResponse(T value, HttpStatusCode status)
        {
            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent(SharedJson.Serialize(value), Encoding.UTF8, "application/json")
            };
            response.Headers.ETag = new EntityTagHeaderValue("\"" + Version + "\"");
            return response;
        }

        private static string? ReadIfMatch(HttpRequestMessage request)
        {
            if (!request.Headers.TryGetValues("If-Match", out var values))
            {
                return null;
            }

            var raw = values.FirstOrDefault()?.Trim().Trim('"');
            return string.IsNullOrEmpty(raw) ? null : raw;
        }
    }
}
