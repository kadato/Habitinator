using App.Shared.RCL.Components;
using App.Shared.RCL.Services;

using Bunit;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using MudBlazor.Services;

namespace App.Shared.RCL.Tests;

public sealed class SettingsSectionSwitcherTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();

    public SettingsSectionSwitcherTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public void Renders_One_Button_Per_Section()
    {
        var cut = _ctx.Render<SettingsSectionSwitcher>();

        var buttons = cut.FindAll(".settings-section-switcher__btn");
        buttons.Should().HaveCount(6);
        cut.FindAll(".settings-section-switcher__label--full")
            .Select(label => label.TextContent)
            .Should()
            .ContainInOrder("General", "Timer", "Notifications", "Account", "AI assistant", "Integrations");
    }

    [Fact]
    public void Marks_Only_The_Active_Section_Pressed()
    {
        var cut = _ctx.Render<SettingsSectionSwitcher>(p => p
            .Add(c => c.ActiveIndex, SettingsSections.Timer));

        var buttons = cut.FindAll(".settings-section-switcher__btn");
        buttons[SettingsSections.Timer].GetAttribute("aria-pressed").Should().Be("true");
        buttons[SettingsSections.Timer].ClassList.Should().Contain("settings-section-switcher__btn--active");
        buttons.Where((_, index) => index != SettingsSections.Timer)
            .Should()
            .OnlyContain(b => b.GetAttribute("aria-pressed") == "false");
    }

    [Fact]
    public void Clicking_A_Section_Reports_Its_Index()
    {
        var selected = -1;
        var changed = Microsoft.AspNetCore.Components.EventCallback.Factory.Create<int>(
            this, index => selected = index);
        var cut = _ctx.Render<SettingsSectionSwitcher>(p => p
            .Add(c => c.ActiveIndexChanged, changed));

        cut.FindAll(".settings-section-switcher__btn")[SettingsSections.Integrations].Click();

        selected.Should().Be(SettingsSections.Integrations);
    }
}
