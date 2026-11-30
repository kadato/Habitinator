using App.Shared.RCL.Models;

using FluentAssertions;

namespace App.Shared.Tests;

public class ToolInputRulesTests
{
    [Theory]
    [InlineData("Habit", BoardSection.Habit)]
    [InlineData("daily", BoardSection.Daily)]
    [InlineData("TODO", BoardSection.Todo)]
    [InlineData(" Todo ", BoardSection.Todo)]
    public void TryParseSection_AcceptsTheThreeSectionNames(string text, BoardSection expected)
    {
        ToolInputRules.TryParseSection(text, out var section).Should().BeTrue();
        section.Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("habits")]
    [InlineData("0")]
    [InlineData("Done")]
    public void TryParseSection_RejectsUnknownNames(string text)
    {
        ToolInputRules.TryParseSection(text, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("2026-05-06", true)]
    [InlineData(" 2026-05-06 ", true)]
    [InlineData("2026-5-6", false)]
    [InlineData("yesterday", false)]
    [InlineData("", false)]
    public void TryParseIsoDate_RequiresTheWireFormat(string text, bool expected)
    {
        ToolInputRules.TryParseIsoDate(text, out var date).Should().Be(expected);
        if (expected)
        {
            date.Should().Be(new DateOnly(2026, 5, 6));
        }
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("127", 127)]
    [InlineData("weekdays", 62)]
    [InlineData("weekends", 65)]
    [InlineData("all", 127)]
    [InlineData("everyday", 127)]
    [InlineData("Mon,Wed,Fri", 42)]
    [InlineData("Monday Wednesday", 10)]
    [InlineData("Sun", 1)]
    public void TryParseWeekdaySpec_AcceptsMasksNamesAndLists(string text, int expected)
    {
        ToolInputRules.TryParseWeekdaySpec(text, out var mask).Should().BeTrue();
        mask.Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("128")]
    [InlineData("-1")]
    [InlineData("Funday")]
    [InlineData("Mon,Funday")]
    public void TryParseWeekdaySpec_RejectsUnknownValues(string text)
    {
        ToolInputRules.TryParseWeekdaySpec(text, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("Sunday", DayOfWeek.Sunday)]
    [InlineData("sun", DayOfWeek.Sunday)]
    [InlineData("0", DayOfWeek.Sunday)]
    [InlineData("5", DayOfWeek.Friday)]
    [InlineData("Saturday", DayOfWeek.Saturday)]
    public void TryParseDayOfWeek_AcceptsNamesAbbreviationsAndNumbers(string text, DayOfWeek expected)
    {
        ToolInputRules.TryParseDayOfWeek(text, out var day).Should().BeTrue();
        day.Should().Be(expected);
    }

    [Theory]
    [InlineData("7")]
    [InlineData("-1")]
    [InlineData("Funday")]
    [InlineData("")]
    public void TryParseDayOfWeek_RejectsUnknownValues(string text)
    {
        ToolInputRules.TryParseDayOfWeek(text, out _).Should().BeFalse();
    }

    [Fact]
    public void TryParseWeekdayNames_CombinesNamesAndReportsTheBadOne()
    {
        ToolInputRules.TryParseWeekdayNames(["Mon", "3", "Sat"], out var mask, out var invalid)
            .Should().BeTrue();
        mask.Should().Be(74);
        invalid.Should().BeNull();

        ToolInputRules.TryParseWeekdayNames(["Mon", "Funday"], out mask, out invalid).Should().BeFalse();
        mask.Should().Be(0);
        invalid.Should().Be("Funday");
    }

    [Fact]
    public void TryParseWeekdayNames_RejectsEmptyInput()
    {
        ToolInputRules.TryParseWeekdayNames([], out _, out _).Should().BeFalse();
        ToolInputRules.TryParseWeekdayNames(null, out _, out _).Should().BeFalse();
    }
}
