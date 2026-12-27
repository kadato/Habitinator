#pragma warning disable MUD0012

using System.Globalization;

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

public sealed class UserPreferencesSectionTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly IUserPreferencesService _preferencesService = Substitute.For<IUserPreferencesService>();
    private readonly IUserNotifier _notifier = Substitute.For<IUserNotifier>();
    private readonly IUserTimeZoneService _timeZoneService = Substitute.For<IUserTimeZoneService>();

    public UserPreferencesSectionTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddSingleton<IUserPreferencesService>(_preferencesService);
        _ctx.Services.AddSingleton<IUserNotifier>(_notifier);
        _ctx.Services.AddSingleton<IUserTimeZoneService>(_timeZoneService);

        _ctx.Render<MudPopoverProvider>();

        _timeZoneService.TimeZoneId.Returns("UTC");
        _timeZoneService.IsDetected.Returns(true);
        _timeZoneService.GetTimeZoneAbbreviation().Returns("UTC");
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

        var cut = _ctx.Render<UserPreferencesSection>();

        cut.FindComponents<MudSkeleton>().Should().NotBeEmpty();
    }

    [Fact]
    public void Renders_Preferences_OnceLoaded()
    {
        var prefs = new UserPreferences
        {
            DisplayName = "Jane Doe",
            DateFormat = "yyyy-MM-dd",
            DayStartLocalTime = TimeSpan.FromHours(5),
            TimeZoneOverrideId = "America/New_York",
            Theme = AppTheme.Dark
        };
        _preferencesService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(prefs));

        var cut = _ctx.Render<UserPreferencesSection>();

        var textFields = cut.FindComponents<MudTextField<string>>();
        textFields.Should().Contain(f => f.Instance.Value == "Jane Doe");
        var dateFormatSelect = cut.FindComponents<MudSelect<string>>()[0];
        dateFormatSelect.Instance.Value.Should().Be("yyyy-MM-dd");

        var timePicker = cut.FindComponent<MudTimePicker>();
        timePicker.Instance.Time.Should().Be(TimeSpan.FromHours(5));

        var tzSelect = cut.FindComponents<MudSelect<string>>()[1];
        tzSelect.Instance.Value.Should().Be("America/New_York");

        // Theme is now a 2-state toggle, MudSwitch plus MudButton, not a MudSelect
        var themeSwitch = cut.FindComponents<MudSwitch<bool>>()[0];
        // Preference is Dark, pinned, so "Sync with system" is OFF
        themeSwitch.Instance.Value.Should().BeFalse();
        cut.Markup.Should().Contain("Light mode");
    }

    [Fact]
    public async Task AutoSaves_DisplayName_OnBlur()
    {
        var prefs = new UserPreferences
        {
            DisplayName = "Jane Doe",
            DateFormat = "yyyy-MM-dd",
            DayStartLocalTime = TimeSpan.FromHours(5)
        };
        _preferencesService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(prefs));

        var cut = _ctx.Render<UserPreferencesSection>();
        var displayNameField = cut.FindComponents<MudTextField<string>>()[0];

        await cut.InvokeAsync(() => displayNameField.Instance.ValueChanged.InvokeAsync("Jane Smith"));
        await cut.InvokeAsync(() => displayNameField.Instance.OnBlur.InvokeAsync(new Microsoft.AspNetCore.Components.Web.FocusEventArgs()));

        await _preferencesService.Received().SaveAsync(Arg.Is<UserPreferences>(p => p != null && p.DisplayName == "Jane Smith"));
    }

    [Fact]
    public async Task AutoSaves_DateFormat_OnSelect()
    {
        var prefs = new UserPreferences
        {
            DisplayName = "Jane Doe",
            DateFormat = "yyyy-MM-dd"
        };
        _preferencesService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(prefs));

        var cut = _ctx.Render<UserPreferencesSection>();
        var dateFormatField = cut.FindComponents<MudSelect<string>>()[0];

        await cut.InvokeAsync(() => dateFormatField.Instance.ValueChanged.InvokeAsync("dd/MM/yyyy"));

        await _preferencesService.Received().SaveAsync(Arg.Is<UserPreferences>(p => p != null && p.DateFormat == "dd/MM/yyyy"));
    }

    [Fact]
    public async Task AutoSaves_DayStart_Immediately()
    {
        var prefs = new UserPreferences
        {
            DayStartLocalTime = TimeSpan.FromHours(5)
        };
        _preferencesService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(prefs));

        var cut = _ctx.Render<UserPreferencesSection>();
        var timePicker = cut.FindComponent<MudTimePicker>();

        await cut.InvokeAsync(() => timePicker.Instance.TimeChanged.InvokeAsync(TimeSpan.FromHours(7)));

        await _preferencesService.Received().SaveAsync(Arg.Is<UserPreferences>(p => p != null && p.DayStartLocalTime == TimeSpan.FromHours(7)));
    }

    [Fact]
    public async Task AutoSaves_TimeZone_Immediately()
    {
        var prefs = new UserPreferences
        {
            TimeZoneOverrideId = "UTC"
        };
        _preferencesService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(prefs));

        var cut = _ctx.Render<UserPreferencesSection>();
        var tzSelect = cut.FindComponents<MudSelect<string>>()[1];

        await cut.InvokeAsync(() => tzSelect.Instance.ValueChanged.InvokeAsync("Europe/London"));

        await _preferencesService.Received().SaveAsync(Arg.Is<UserPreferences>(p => p != null && p.TimeZoneOverrideId == "Europe/London"));
        _timeZoneService.Received().SetOverride("Europe/London");
    }

    [Fact]
    public async Task AutoSaves_Theme_WhenTogglingOffSystemSync()
    {
        var prefs = new UserPreferences
        {
            Theme = AppTheme.System
        };
        _preferencesService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(prefs));

        var cut = _ctx.Render<UserPreferencesSection>();

        // The first MudSwitch<bool> is the "Sync with system" theme switch
        var themeSwitch = cut.FindComponents<MudSwitch<bool>>()[0];

        // Initial: Sync with system is ON
        themeSwitch.Instance.Value.Should().BeTrue();

        await cut.InvokeAsync(() => themeSwitch.Instance.ValueChanged.InvokeAsync(false));

        await _preferencesService.Received().SaveAsync(Arg.Is<UserPreferences>(p => p != null && p.Theme == AppTheme.Dark));
    }

    [Fact]
    public async Task AutoSaves_Theme_WhenTogglingPinnedTheme()
    {
        var prefs = new UserPreferences
        {
            Theme = AppTheme.Dark
        };
        _preferencesService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(prefs));

        var cut = _ctx.Render<UserPreferencesSection>();

        // Theme is dark, so "Sync with system" is OFF, and button shows "Light mode"
        var themeSwitch = cut.FindComponents<MudSwitch<bool>>()[0];
        await cut.WaitForAssertionAsync(() => themeSwitch.Instance.Value.Should().BeFalse());

        // Click the toggle button to switch from Dark to Light. Find it inside the
        // dispatcher so a render that finishes with the loaded preferences cannot replace
        // the button's event handler between the lookup and the click.
        await cut.InvokeAsync(() =>
        {
            var themeBtn = cut.FindAll(".text-transform-none").First(b => b.TextContent.Contains("mode"));
            themeBtn.Click();
        });

        await _preferencesService.Received().SaveAsync(Arg.Is<UserPreferences>(p => p != null && p.Theme == AppTheme.Light));
    }

    [Fact]
    public async Task Displays_ValidationError_IfDisplayNameTooLong()
    {
        var prefs = new UserPreferences
        {
            DisplayName = "Jane Doe"
        };
        _preferencesService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(prefs));

        var cut = _ctx.Render<UserPreferencesSection>();
        var displayNameField = cut.FindComponents<MudTextField<string>>()[0];

        var longName = new string('A', 41);
        await cut.InvokeAsync(() => displayNameField.Instance.ValueChanged.InvokeAsync(longName));
        await cut.InvokeAsync(() => displayNameField.Instance.OnBlur.InvokeAsync(new Microsoft.AspNetCore.Components.Web.FocusEventArgs()));

        displayNameField.Instance.Error.Should().BeTrue();
        displayNameField.Instance.ErrorText.Should().Be("Display name must be 40 characters or fewer.");
        await _preferencesService.DidNotReceiveWithAnyArgs().SaveAsync(null!);
    }

    [Fact]
    public async Task Displays_ValidationError_IfDateFormatInvalid()
    {
        var prefs = new UserPreferences
        {
            DateFormat = "yyyy-MM-dd"
        };
        _preferencesService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(prefs));

        var cut = _ctx.Render<UserPreferencesSection>();
        var dateFormatField = cut.FindComponents<MudSelect<string>>()[0];

        await cut.InvokeAsync(() => dateFormatField.Instance.ValueChanged.InvokeAsync("%"));

        dateFormatField.Instance.Error.Should().BeTrue();
        dateFormatField.Instance.ErrorText.Should().Be("Date format is not valid.");
        await _preferencesService.DidNotReceiveWithAnyArgs().SaveAsync(null!);
    }

    [Fact]
    public void Renders_InvalidFormatError_Immediately_IfLoadedFormatIsInvalid()
    {
        var prefs = new UserPreferences
        {
            DateFormat = "%"
        };
        _preferencesService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(prefs));

        var cut = _ctx.Render<UserPreferencesSection>();
        var dateFormatField = cut.FindComponents<MudSelect<string>>()[0];

        dateFormatField.Instance.Error.Should().BeTrue();
        dateFormatField.Instance.ErrorText.Should().Be("Date format is not valid.");
        cut.Markup.Should().Contain("Preview: Invalid format");
    }

    [Fact]
    public async Task Updates_Preview_Dynamically_OnUserInputChange()
    {
        var prefs = new UserPreferences
        {
            DateFormat = "yyyy-MM-dd"
        };
        _preferencesService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(prefs));

        var cut = _ctx.Render<UserPreferencesSection>();
        var dateFormatField = cut.FindComponents<MudSelect<string>>()[0];

        var newFormat = "dd/MM/yyyy";
        var expectedPreview = DateTime.Now.ToString(newFormat, CultureInfo.InvariantCulture);
        await cut.InvokeAsync(() => dateFormatField.Instance.ValueChanged.InvokeAsync(newFormat));

        cut.Markup.Should().Contain($"Preview: {expectedPreview}");
        dateFormatField.Instance.Error.Should().BeFalse();

        await cut.InvokeAsync(() => dateFormatField.Instance.ValueChanged.InvokeAsync("%"));

        cut.Markup.Should().Contain("Preview: Invalid format");
        dateFormatField.Instance.Error.Should().BeTrue();
        dateFormatField.Instance.ErrorText.Should().Be("Date format is not valid.");
    }

    [Theory]
    [InlineData("yyyy-MM-dd")]
    [InlineData("dd/MM/yyyy")]
    [InlineData("MM/dd/yyyy")]
    [InlineData("yyyy.MM.dd")]
    [InlineData("dd-MMM-yyyy")]
    [InlineData("yyyy/MM/dd HH:mm")]
    [InlineData("yyyy")]
    [InlineData("MM-dd")]
    public async Task Allows_Saving_Typical_ValidFormats_OnSelect(string validFormat)
    {
        var prefs = new UserPreferences
        {
            DateFormat = "yyyy-MM-dd"
        };
        _preferencesService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(prefs));

        var cut = _ctx.Render<UserPreferencesSection>();
        var dateFormatField = cut.FindComponents<MudSelect<string>>()[0];

        await cut.InvokeAsync(() => dateFormatField.Instance.ValueChanged.InvokeAsync(validFormat));

        dateFormatField.Instance.Error.Should().BeFalse();
        await _preferencesService.Received().SaveAsync(Arg.Is<UserPreferences>(p => p != null && p.DateFormat == validFormat));
    }

    [Theory]
    [InlineData("%")]
    [InlineData("z")] // Invalid single-character format specifier
    [InlineData("yyyy-MM-dd %")] // Trailing percent sign without a format specifier
    [InlineData("yyyy-MM-dd \\")] // Trailing escape character without a character to escape
    public async Task Blocks_Saving_And_DisplaysError_For_Typical_InvalidFormats_OnSelect(string invalidFormat)
    {
        var prefs = new UserPreferences
        {
            DateFormat = "yyyy-MM-dd"
        };
        _preferencesService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(prefs));

        var cut = _ctx.Render<UserPreferencesSection>();
        var dateFormatField = cut.FindComponents<MudSelect<string>>()[0];

        await cut.InvokeAsync(() => dateFormatField.Instance.ValueChanged.InvokeAsync(invalidFormat));

        dateFormatField.Instance.Error.Should().BeTrue();
        dateFormatField.Instance.ErrorText.Should().Be("Date format is not valid.");
        await _preferencesService.DidNotReceiveWithAnyArgs().SaveAsync(null!);
    }

    [Fact]
    public async Task Clears_Error_And_Saves_When_Corrected_From_Invalid_To_Valid()
    {
        var prefs = new UserPreferences
        {
            DateFormat = "yyyy-MM-dd"
        };
        _preferencesService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(prefs));

        var cut = _ctx.Render<UserPreferencesSection>();
        var dateFormatField = cut.FindComponents<MudSelect<string>>()[0];

        await cut.InvokeAsync(() => dateFormatField.Instance.ValueChanged.InvokeAsync("%"));

        dateFormatField.Instance.Error.Should().BeTrue();
        await _preferencesService.DidNotReceiveWithAnyArgs().SaveAsync(null!);

        await cut.InvokeAsync(() => dateFormatField.Instance.ValueChanged.InvokeAsync("dd/MM/yyyy"));

        dateFormatField.Instance.Error.Should().BeFalse();
        dateFormatField.Instance.ErrorText.Should().BeNull();
        await _preferencesService.Received().SaveAsync(Arg.Is<UserPreferences>(p => p != null && p.DateFormat == "dd/MM/yyyy"));
    }

    [Fact]
    public void Displays_ErrorAlert_OnLoadException()
    {
        _preferencesService.GetAsync(Arg.Any<CancellationToken>()).Returns(x => Task.FromException<UserPreferences>(new InvalidOperationException("Network failure")));

        var cut = _ctx.Render<UserPreferencesSection>();

        cut.Markup.Should().Contain("Preferences unavailable");
        cut.FindComponents<MudAlert>().Should().BeEmpty("inline alert is replaced by toast + minimal fallback");
        cut.Markup.Should().Contain("Retry");
    }

    [Fact]
    public async Task Changes_EnableKeyboardShortcuts_And_Saves()
    {
        var prefs = new UserPreferences
        {
            EnableKeyboardShortcuts = true
        };
        _preferencesService.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(prefs));

        var cut = _ctx.Render<UserPreferencesSection>();
        // There are now 2 MudSwitch<bool>: theme sync + keyboard shortcuts
        var switches = cut.FindComponents<MudSwitch<bool>>();
        var kbSwitch = switches.Last(s => s.Instance.Label == "Enable keyboard shortcuts");
        kbSwitch.Instance.Value.Should().BeTrue();

        await cut.InvokeAsync(() => kbSwitch.Instance.ValueChanged.InvokeAsync(false));

        await _preferencesService.Received().SaveAsync(Arg.Is<UserPreferences>(p => p != null && !p.EnableKeyboardShortcuts));
    }
}
