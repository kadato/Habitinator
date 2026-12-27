using App.Shared.RCL.Services;

using FluentAssertions;

using NSubstitute;

namespace App.Shared.Tests;

public sealed class JsDailyRetroPromptStoreTests
{
    [Fact]
    public async Task SetPromptResolvedForTodayAsync_WritesTheEffectiveUserDay()
    {
        var (store, values) = CreateSettingsStore();
        var service = new JsDailyRetroPromptStore(store, new FixedSession(), new TestUserDayService { Today = new DateOnly(2026, 11, 21) });

        await service.SetPromptResolvedForTodayAsync();

        values.Values.Should().ContainSingle().Which.Should().Be("2026-11-21");
    }

    [Fact]
    public async Task GetLastPromptResolvedLocalDateAsync_WaitsForSessionReadyBeforeReadingUserKey()
    {
        var (store, _) = CreateSettingsStore();
        store.Write("habitinator.dailyRetro.ymd", "2026-11-21");
        var session = new DelayedSession();
        var service = new JsDailyRetroPromptStore(store, session, new TestUserDayService { Today = new DateOnly(2026, 11, 21) });

        var readTask = service.GetLastPromptResolvedLocalDateAsync();
        readTask.IsCompleted.Should().BeFalse();

        session.Complete("user@example.test");
        var resolved = await readTask;

        resolved.Should().BeNull("the anonymous fallback key must not suppress an authenticated user's retro prompt");
    }

    private sealed class DelayedSession : IClientSessionProvider
    {
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsLoggedIn => Email is not null;

        public string? Email { get; private set; }

#pragma warning disable CS0067 // Interface event is not raised by this test double.
        public event EventHandler? Changed;
#pragma warning restore CS0067

        public Task WaitForReadyAsync(CancellationToken cancellationToken = default) =>
            _ready.Task.WaitAsync(cancellationToken);

        public void Complete(string email)
        {
            Email = email;
            _ready.TrySetResult();
        }
    }

    private sealed class FixedSession : IClientSessionProvider
    {
        public bool IsLoggedIn => true;

        public string? Email => "test@example.test";

#pragma warning disable CS0067 // Interface event is not raised by this test double.
        public event EventHandler? Changed;
#pragma warning restore CS0067
    }

    private static (ILocalSettingsStore Store, Dictionary<string, string> Values) CreateSettingsStore()
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var store = Substitute.For<ILocalSettingsStore>();
        store.Read(Arg.Any<string>(), Arg.Any<string?>())
            .Returns(call => values.TryGetValue(call.ArgAt<string>(0), out var value) ? value : call.ArgAt<string?>(1));
        store.When(s => s.Write(Arg.Any<string>(), Arg.Any<string>()))
            .Do(call => values[call.ArgAt<string>(0)] = call.ArgAt<string>(1));
        return (store, values);
    }
}
