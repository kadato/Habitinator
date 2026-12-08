using App.Shared.RCL.Services;

using FluentAssertions;

namespace App.Shared.Tests;

public sealed class JsDailyRetroPromptStoreTests
{
    [Fact]
    public async Task SetPromptResolvedForTodayAsync_WritesTheEffectiveUserDay()
    {
        var store = new MemorySettingsStore();
        var service = new JsDailyRetroPromptStore(store, new FixedSession(), new FixedUserDay(new DateOnly(2026, 11, 21)));

        await service.SetPromptResolvedForTodayAsync();

        store.Values.Values.Should().ContainSingle().Which.Should().Be("2026-11-21");
    }

    [Fact]
    public async Task GetLastPromptResolvedLocalDateAsync_WaitsForSessionReadyBeforeReadingUserKey()
    {
        var store = new MemorySettingsStore();
        store.Write("habitinator.dailyRetro.ymd", "2026-11-21");
        var session = new DelayedSession();
        var service = new JsDailyRetroPromptStore(store, session, new FixedUserDay(new DateOnly(2026, 11, 21)));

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

    private sealed class FixedUserDay(DateOnly today) : IUserDayService
    {
#pragma warning disable CS0067 // Interface event is not raised by this test double.
        public event EventHandler? DayChanged;
#pragma warning restore CS0067

        public DateOnly Today => today;

        public TimeSpan DayStartLocalTime => TimeSpan.Zero;

        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void CheckForDayChange()
        {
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

    private sealed class MemorySettingsStore : ILocalSettingsStore
    {
        public Dictionary<string, string> Values { get; } = [];

        public string? Read(string key, string? defaultValue = null) =>
            Values.TryGetValue(key, out var value) ? value : defaultValue;

        public void Write(string key, string value) => Values[key] = value;
    }
}
