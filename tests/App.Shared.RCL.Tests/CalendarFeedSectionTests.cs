#pragma warning disable MUD0012

using App.Shared.RCL.Components;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Remote;

using Bunit;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using MudBlazor;
using MudBlazor.Services;

using NSubstitute;

namespace App.Shared.RCL.Tests;

public sealed class CalendarFeedSectionTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly IRenderedComponent<MudDialogProvider> _dialogProvider;
    private readonly ICalendarFeedClientService _feed = Substitute.For<ICalendarFeedClientService>();
    private readonly IUserNotifier _notifier = Substitute.For<IUserNotifier>();

    public CalendarFeedSectionTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddSingleton(_feed);
        _ctx.Services.AddSingleton(_notifier);
        _ctx.Render<MudPopoverProvider>();
        _dialogProvider = _ctx.Render<MudDialogProvider>();
        _feed.GetStatusAsync(Arg.Any<CancellationToken>())
            .Returns(new CalendarFeedStatusDto(false, null, null));
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public async Task Renders_an_active_feed()
    {
        var created = DateTimeOffset.UtcNow.AddDays(-2);
        var used = DateTimeOffset.UtcNow.AddHours(-1);
        _feed.GetStatusAsync(Arg.Any<CancellationToken>())
            .Returns(new CalendarFeedStatusDto(true, created, used));

        var cut = _ctx.Render<CalendarFeedSection>();

        await cut.WaitForAssertionAsync(() => cut.Markup.Should().Contain("Rotate URL"));
        cut.Markup.Should().Contain("Calendar feed");
        cut.Markup.Should().Contain("Revoke");
        cut.Markup.Should().Contain("Last used");
    }

    [Fact]
    public async Task Creates_a_feed_and_shows_the_url_once()
    {
        var created = DateTimeOffset.UtcNow;
        _feed.CreateAsync(Arg.Any<CancellationToken>())
            .Returns(new CalendarFeedTokenDto("https://habitinator.test/calendar/secret.ics", created));

        var cut = _ctx.Render<CalendarFeedSection>();
        await cut.WaitForAssertionAsync(() => cut.Markup.Should().Contain("Create feed URL"));

        await cut.FindAll("button").Single(b => b.TextContent.Trim() == "Create feed URL").ClickAsync();

        await cut.WaitForAssertionAsync(() => cut.Markup.Should().Contain("https://habitinator.test/calendar/secret.ics"));
        cut.Markup.Should().Contain("Copy it now");
        cut.Markup.Should().Contain("Rotate URL");
        cut.Markup.Should().Contain("Never used.");
        await _notifier.Received(1).NotifyAsync("Calendar feed ready. Copy the URL now.", Severity.Success);
    }

    [Fact]
    public async Task Rotate_Does_Nothing_When_The_Confirmation_Is_Cancelled()
    {
        _feed.GetStatusAsync(Arg.Any<CancellationToken>())
            .Returns(new CalendarFeedStatusDto(true, DateTimeOffset.UtcNow.AddDays(-1), null));

        var cut = _ctx.Render<CalendarFeedSection>();
        await cut.WaitForAssertionAsync(() => cut.Markup.Should().Contain("Rotate URL"));

        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Rotate URL").Click());
        await _dialogProvider.WaitForAssertionAsync(() =>
            _dialogProvider.FindAll("button").Any(b => b.TextContent.Trim() == "Cancel").Should().BeTrue());
        await _dialogProvider.InvokeAsync(() =>
            _dialogProvider.FindAll("button").Single(b => b.TextContent.Trim() == "Cancel").Click());

        await _feed.DidNotReceive().CreateAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Revokes_after_confirmation()
    {
        _feed.GetStatusAsync(Arg.Any<CancellationToken>())
            .Returns(new CalendarFeedStatusDto(true, DateTimeOffset.UtcNow.AddDays(-1), null));
        _feed.RevokeAsync(Arg.Any<CancellationToken>()).Returns(true);

        var cut = _ctx.Render<CalendarFeedSection>();
        await cut.WaitForAssertionAsync(() => cut.Markup.Should().Contain("Revoke"));

        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Revoke").Click());
        await _dialogProvider.WaitForAssertionAsync(() =>
            _dialogProvider.FindAll("button").Any(b => b.TextContent.Trim() == "Revoke").Should().BeTrue());
        await _dialogProvider.InvokeAsync(() =>
            _dialogProvider.FindAll("button").Single(b => b.TextContent.Trim() == "Revoke").Click());

        await _feed.Received(1).RevokeAsync(Arg.Any<CancellationToken>());
        await cut.WaitForAssertionAsync(() => cut.Markup.Should().Contain("Create feed URL"));
        await _notifier.Received(1).NotifyAsync("Calendar feed revoked.", Severity.Success);
    }

    [Fact]
    public async Task Shows_a_load_error()
    {
        _feed.GetStatusAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException<CalendarFeedStatusDto>(new InvalidOperationException("Feed unavailable.")));

        var cut = _ctx.Render<CalendarFeedSection>();

        await cut.WaitForAssertionAsync(() => cut.Markup.Should().Contain("Feed unavailable."));
    }
}
