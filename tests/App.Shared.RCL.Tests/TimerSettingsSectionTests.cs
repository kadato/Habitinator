#pragma warning disable MUD0012

using App.Shared.RCL.Components;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Bunit;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using MudBlazor;
using MudBlazor.Services;

using NSubstitute;

namespace App.Shared.RCL.Tests;

public sealed class TimerSettingsSectionTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly IUserPreferencesService _preferencesService = Substitute.For<IUserPreferencesService>();
    private readonly IUserNotifier _notifier = Substitute.For<IUserNotifier>();

    public TimerSettingsSectionTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddSingleton<IUserPreferencesService>(_preferencesService);
        _ctx.Services.AddSingleton<IUserNotifier>(_notifier);
        _ctx.Render<MudPopoverProvider>();
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public void Renders_LoadingSkeletons_Initially()
    {
        var tcs = new TaskCompletionSource<UserPreferences>();
        _preferencesService.GetAsync(Arg.Any<CancellationToken>()).Returns(tcs.Task);

        var cut = _ctx.Render<TimerSettingsSection>();

        cut.FindComponents<MudSkeleton>().Should().NotBeEmpty();
        cut.Markup.Should().NotContain("Pomodoro timer");
    }

    [Fact]
    public void Renders_The_Saved_Durations()
    {
        _preferencesService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(new UserPreferences
        {
            PomodoroWorkDurationMinutes = 50,
            PomodoroShortBreakMinutes = 10,
            PomodoroLongBreakMinutes = 30,
            PomodoroCyclesBeforeLongBreak = 2
        }));

        var cut = _ctx.Render<TimerSettingsSection>();

        var fields = cut.FindComponents<MudNumericField<int>>();
        fields.Should().HaveCount(4);
        fields.Select(f => f.Instance.Value).Should().Equal(50, 10, 30, 2);
        cut.Markup.Should().Contain("Pomodoro timer");
    }

    [Fact]
    public void Increment_Button_Saves_The_New_Work_Duration()
    {
        _preferencesService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(new UserPreferences
        {
            PomodoroWorkDurationMinutes = 25
        }));

        var cut = _ctx.Render<TimerSettingsSection>();

        cut.Find("button[aria-label='Increase work duration']").Click();

        _preferencesService.Received().SaveAsync(Arg.Is<UserPreferences>(p => p.PomodoroWorkDurationMinutes == 26));
    }

    [Fact]
    public void Decrement_Button_Stops_At_The_Minimum()
    {
        _preferencesService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(new UserPreferences
        {
            PomodoroWorkDurationMinutes = 1
        }));

        var cut = _ctx.Render<TimerSettingsSection>();

        cut.Find("button[aria-label='Decrease work duration']").Click();

        _preferencesService.Received().SaveAsync(Arg.Is<UserPreferences>(p => p.PomodoroWorkDurationMinutes == 1));
    }

    [Fact]
    public async Task Numeric_Field_Saves_On_Blur()
    {
        _preferencesService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(new UserPreferences
        {
            PomodoroShortBreakMinutes = 5
        }));

        var cut = _ctx.Render<TimerSettingsSection>();
        var shortBreak = cut.FindComponents<MudNumericField<int>>()[1];

        await cut.InvokeAsync(() => shortBreak.Instance.ValueChanged.InvokeAsync(12));
        await cut.InvokeAsync(() => shortBreak.Instance.OnBlur.InvokeAsync(new Microsoft.AspNetCore.Components.Web.FocusEventArgs()));

        await _preferencesService.Received().SaveAsync(Arg.Is<UserPreferences>(p => p.PomodoroShortBreakMinutes == 12));
    }

    [Fact]
    public void Renders_A_Retry_When_Loading_Fails()
    {
        _preferencesService.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException<UserPreferences>(new InvalidOperationException("Network failure")));

        var cut = _ctx.Render<TimerSettingsSection>();

        cut.Markup.Should().Contain("Timer settings unavailable");
        cut.Markup.Should().Contain("Retry");

        _preferencesService.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new UserPreferences()));

        cut.Find("button.mud-button-root").Click();

        cut.Markup.Should().Contain("Pomodoro timer");
    }
}
