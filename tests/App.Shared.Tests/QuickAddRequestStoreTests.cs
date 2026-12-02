using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using FluentAssertions;

namespace App.Shared.Tests;

public class QuickAddRequestStoreTests
{
    [Fact]
    public void TryTake_ReturnsFalseUntilARequestArrives()
    {
        var store = new QuickAddRequestStore();

        store.TryTake(out _).Should().BeFalse();
    }

    [Fact]
    public void TryTake_ReturnsTheRequestOnce()
    {
        var store = new QuickAddRequestStore();
        store.Request(BoardSection.Daily);

        store.TryTake(out var section).Should().BeTrue();
        section.Should().Be(BoardSection.Daily);
        store.TryTake(out _).Should().BeFalse();
    }

    [Fact]
    public void Request_KeepsOnlyTheNewestSection()
    {
        var store = new QuickAddRequestStore();
        store.Request(BoardSection.Daily);
        store.Request(BoardSection.Todo);

        store.TryTake(out var section).Should().BeTrue();
        section.Should().Be(BoardSection.Todo);
    }

    [Fact]
    public void Request_RaisesTheRequestedEvent()
    {
        var store = new QuickAddRequestStore();
        var raised = 0;
        store.Requested += (_, _) => raised++;

        store.Request(BoardSection.Habit);

        raised.Should().Be(1);
    }
}
