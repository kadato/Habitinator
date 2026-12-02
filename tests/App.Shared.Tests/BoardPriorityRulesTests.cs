using App.Shared.RCL.Models;

using FluentAssertions;

namespace App.Shared.Tests;

public sealed class BoardPriorityRulesTests
{
    [Theory]
    [InlineData("None", BoardPriority.None)]
    [InlineData("low", BoardPriority.Low)]
    [InlineData("MEDIUM", BoardPriority.Medium)]
    [InlineData("High", BoardPriority.High)]
    [InlineData("urgent", BoardPriority.Urgent)]
    [InlineData("p1", BoardPriority.Urgent)]
    [InlineData("", BoardPriority.None)]
    [InlineData(null, BoardPriority.None)]
    public void TryParse_reads_a_level_name(string? text, BoardPriority expected)
    {
        BoardPriorityRules.TryParse(text, out var priority).Should().BeTrue();
        priority.Should().Be(expected);
    }

    [Theory]
    [InlineData("banana")]
    [InlineData("1")]
    [InlineData("-1")]
    [InlineData("p2")]
    public void TryParse_rejects_an_unknown_value(string text)
    {
        BoardPriorityRules.TryParse(text, out var priority).Should().BeFalse();
        priority.Should().Be(BoardPriority.None);
    }

    [Fact]
    public void Normalize_maps_an_unknown_number_to_none()
    {
        BoardPriorityRules.Normalize((BoardPriority)99).Should().Be(BoardPriority.None);
        BoardPriorityRules.Normalize(-3).Should().Be(BoardPriority.None);
        BoardPriorityRules.Normalize(2).Should().Be(BoardPriority.Medium);
    }

    [Theory]
    [InlineData(BoardPriority.None, false)]
    [InlineData(BoardPriority.Low, false)]
    [InlineData(BoardPriority.Medium, false)]
    [InlineData(BoardPriority.High, true)]
    [InlineData(BoardPriority.Urgent, true)]
    public void IsHigh_starts_at_the_threshold(BoardPriority priority, bool expected)
    {
        BoardPriorityRules.IsHigh(priority).Should().Be(expected);
    }
}
