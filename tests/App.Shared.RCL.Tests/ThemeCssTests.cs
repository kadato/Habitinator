using App.Shared.RCL.Themes;

using FluentAssertions;

namespace App.Shared.RCL.Tests;

public sealed class ThemeCssTests
{
    [Fact]
    public void BothScopedStyleElements_Emits_Light_And_Dark_Html_Selectors()
    {
        var css = HabitinatorThemeCss.BothScopedStyleElements;

        css.Should().Contain("html.light-theme");
        css.Should().Contain("html.dark-theme");
        css.Should().NotContain(":root");
        css.Should().Contain("--mud-palette-background");
    }
}
