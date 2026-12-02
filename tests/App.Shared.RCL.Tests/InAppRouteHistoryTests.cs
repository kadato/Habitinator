using App.Shared.RCL.Services;

using FluentAssertions;

namespace App.Shared.RCL.Tests;

public class InAppRouteHistoryTests
{
    [Fact]
    public void FirstRoute_SetsCurrentWithoutHistory()
    {
        var history = new InAppRouteHistory();

        history.Track("https://localhost/");

        history.Current.Should().Be("https://localhost/");
        history.Count.Should().Be(0);
        history.TryPop(out _).Should().BeFalse();
    }

    [Fact]
    public void DifferentPath_PushesThePreviousRoute()
    {
        var history = new InAppRouteHistory();

        history.Track("https://localhost/");
        history.Track("https://localhost/upcoming");

        history.Current.Should().Be("https://localhost/upcoming");
        history.Count.Should().Be(1);
        history.TryPop(out var previous).Should().BeTrue();
        previous.Should().Be("https://localhost/");
        history.Count.Should().Be(0);
    }

    [Fact]
    public void QueryChangeOnTheSamePath_ReplacesTheCurrentEntry()
    {
        var history = new InAppRouteHistory();

        history.Track("https://localhost/upcoming?date=2026-12-01");
        history.Track("https://localhost/upcoming?date=2026-12-02");

        history.Current.Should().Be("https://localhost/upcoming?date=2026-12-02");
        history.Count.Should().Be(0);
        history.TryPop(out _).Should().BeFalse();
    }

    [Fact]
    public void SameUri_DoesNothing()
    {
        var history = new InAppRouteHistory();

        history.Track("https://localhost/settings");
        history.Track("https://localhost/settings");

        history.Count.Should().Be(0);
    }

    [Fact]
    public void TrailingSlashAndCase_CountAsTheSamePath()
    {
        var history = new InAppRouteHistory();

        history.Track("https://localhost/Upcoming/?date=2026-12-01");
        history.Track("https://localhost/upcoming?date=2026-12-02");

        history.Count.Should().Be(0);
        history.Current.Should().Be("https://localhost/upcoming?date=2026-12-02");
    }

    [Fact]
    public void Capacity_DropsTheOldestRoute()
    {
        var history = new InAppRouteHistory(capacity: 2);

        history.Track("https://localhost/a");
        history.Track("https://localhost/b");
        history.Track("https://localhost/c");
        history.Track("https://localhost/d");

        history.Count.Should().Be(2);
        history.TryPop(out var newest).Should().BeTrue();
        newest.Should().Be("https://localhost/c");
        history.TryPop(out var oldest).Should().BeTrue();
        oldest.Should().Be("https://localhost/b");
        history.TryPop(out _).Should().BeFalse();
    }

    [Fact]
    public void ReplaceCurrent_KeepsTheBackNavigationOutOfTheStack()
    {
        var history = new InAppRouteHistory();
        history.Track("https://localhost/");
        history.Track("https://localhost/settings");

        history.TryPop(out var previous).Should().BeTrue();
        history.ReplaceCurrent(previous);
        history.Track(previous);

        history.Current.Should().Be("https://localhost/");
        history.Count.Should().Be(0);
    }

    [Fact]
    public void Clear_ResetsEverything()
    {
        var history = new InAppRouteHistory();
        history.Track("https://localhost/");
        history.Track("https://localhost/settings");

        history.Clear();

        history.Current.Should().BeNull();
        history.Count.Should().Be(0);
        history.TryPop(out _).Should().BeFalse();
    }

    [Fact]
    public void RelativeUris_WorkTheSameWay()
    {
        var history = new InAppRouteHistory();

        history.Track("upcoming?date=2026-12-01");
        history.Track("upcoming?date=2026-12-02");
        history.Track("settings");

        history.Count.Should().Be(1);
        history.TryPop(out var previous).Should().BeTrue();
        previous.Should().Be("upcoming?date=2026-12-02");
    }
}
