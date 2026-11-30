using App.Web.Mcp;

using FluentAssertions;

namespace App.Web.IntegrationTests;

public sealed class McpInputTests
{
    [Fact]
    public void BlankWeekdayNames_KeepTheCurrentSchedule()
    {
        McpInput.ResolveWeekdaysWithNames(null, [""], 42).Should().Be(42);
        McpInput.ResolveWeekdaysWithNames(null, ["  "], 42).Should().Be(42);
    }

    [Fact]
    public void WeekdayNames_OverrideTheMask()
    {
        McpInput.ResolveWeekdaysWithNames(127, ["Mon"], 0).Should().Be(2);
    }
}
