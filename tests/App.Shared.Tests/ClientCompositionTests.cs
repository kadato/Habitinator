using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;
using App.Shared.RCL.Services.CommandPalette;
using App.Shared.RCL.Services.Remote;

using FluentAssertions;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

using MudBlazor;

using NSubstitute;

namespace App.Shared.Tests;

public sealed class ClientCompositionTests
{
    [Fact]
    public void SharedRegistration_ResolvesForBothHostLifetimes()
    {
        ResolveCore(ServiceLifetime.Scoped);
        ResolveCore(ServiceLifetime.Singleton);
    }

    /// <summary>
    ///     The MAUI host builds its session provider from the board store and the sync coordinator,
    ///     so the shared graph must stay acyclic with that shape. A user-day service that pulled
    ///     preferences into the board's constructor closed the loop and crashed the Android app on
    ///     launch, which no compile-only check could see.
    /// </summary>
    [Theory]
    [InlineData(ServiceLifetime.Scoped)]
    [InlineData(ServiceLifetime.Singleton)]
    public void SharedRegistration_ResolvesWhenTheSessionProviderDependsOnTheBoard(ServiceLifetime lifetime)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ILocalSettingsStore, MemorySettingsStore>();
        // The host adapters follow the shared lifetime: scoped in WebAssembly, singleton in MAUI.
        var collection = (IServiceCollection)services;
        collection.Add(new ServiceDescriptor(typeof(IClientSessionProvider), typeof(BoardBoundSession), lifetime));
        collection.Add(new ServiceDescriptor(typeof(ICurrentUserKeyProvider), typeof(MemoryUserKeys), lifetime));
        collection.Add(new ServiceDescriptor(typeof(IBoardLocalStore), typeof(InMemoryBoardLocalStore), lifetime));
        services.AddSingleton<IHttpClientFactory, EmptyHttpFactory>();
        services.AddSingleton(Substitute.For<IJSRuntime>());
        services.AddSingleton(Substitute.For<NavigationManager>());
        services.AddSingleton(Substitute.For<IDialogService>());
        services.AddSingleton(Substitute.For<ISnackbar>());
        services.AddHabitinatorClientCore(lifetime);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<IBoardLocalStoreLifecycle>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IUserDayService>().Should().NotBeNull();
    }

    private static void ResolveCore(ServiceLifetime lifetime)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ILocalSettingsStore, MemorySettingsStore>();
        services.AddSingleton<IClientSessionProvider, MemorySession>();
        services.AddSingleton<ICurrentUserKeyProvider, MemoryUserKeys>();
        services.AddSingleton<IBoardLocalStore, InMemoryBoardLocalStore>();
        services.AddSingleton<IHttpClientFactory, EmptyHttpFactory>();
        services.AddSingleton(Substitute.For<IJSRuntime>());
        services.AddSingleton(Substitute.For<NavigationManager>());
        services.AddSingleton(Substitute.For<IDialogService>());
        services.AddSingleton(Substitute.For<ISnackbar>());
        services.AddHabitinatorClientCore(lifetime);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<IUserDayService>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IBoardDataService>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IBoardReadService>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IBoardMutationService>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<ICommandPaletteService>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<ITimerSessionLogService>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IUserNotifier>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IDailyRetroPromptStore>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IActivityStatisticsReader>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IUserDataImportService>().Should().NotBeNull();
    }

    private sealed class MemorySettingsStore : ILocalSettingsStore
    {
        private readonly Dictionary<string, string> _values = [];

        public string? Read(string key, string? defaultValue = null) =>
            _values.TryGetValue(key, out var value) ? value : defaultValue;

        public void Write(string key, string value) => _values[key] = value;
    }

    private sealed class MemorySession : IClientSessionProvider
    {
        public bool IsLoggedIn => true;

        public string? Email => "test@example.test";

#pragma warning disable CS0067 // Interface event is not raised by this test double.
        public event EventHandler? Changed;
#pragma warning restore CS0067
    }

    /// <summary>Mirrors the MAUI session, which takes the board store and the sync coordinator.</summary>
#pragma warning disable S1144, S4487 // The constructor parameters are what closes the dependency loop.
    private sealed class BoardBoundSession(
        IBoardLocalStoreLifecycle lifecycle,
        BoardSyncCoordinator coordinator) : IClientSessionProvider
    {
        public bool IsLoggedIn => true;

        public string? Email => "test@example.test";

#pragma warning disable CS0067 // Interface event is not raised by this test double.
        public event EventHandler? Changed;
#pragma warning restore CS0067

        public object Board => (lifecycle, coordinator);
    }
#pragma warning restore S1144, S4487

    private sealed class MemoryUserKeys : ICurrentUserKeyProvider
    {
        public Task<string?> GetUserKeyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>("TEST@EXAMPLE.TEST");

        public Task<bool> HasAuthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    private sealed class EmptyHttpFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new EmptyHandler())
        {
            BaseAddress = new Uri("https://test.local/")
        };

        private sealed class EmptyHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        }
    }
}
