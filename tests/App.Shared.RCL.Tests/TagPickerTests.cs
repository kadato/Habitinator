using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Bunit;

using FluentAssertions;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

using MudBlazor.Services;

using NSubstitute;

namespace App.Shared.RCL.Tests;

public sealed class TagPickerTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly IBoardReadService _boardData = Substitute.For<IBoardReadService>();

    public TagPickerTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddSingleton(_boardData);
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public void Arrow_Keys_Move_The_Active_Tag_And_Enter_Adds_It()
    {
        var changed = string.Empty;
        var habit = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Run",
            Tags = "health,home",
        };
        var cut = _ctx.Render<TagPicker>(parameters => parameters
            .Add(p => p.Habits, [habit])
            .Add(p => p.Dailies, Array.Empty<BoardItem>())
            .Add(p => p.Todos, Array.Empty<BoardItem>())
            .Add(p => p.TagsChanged, EventCallback.Factory.Create<string>(this, value => changed = value)));

        cut.Find(".habit-tag-picker__control").Click();
        cut.WaitForState(() => cut.FindAll(".habit-tag-picker__option").Count > 0, TimeSpan.FromSeconds(5));

        cut.Find(".habit-tag-picker__search").Input("he");
        cut.WaitForAssertion(() => cut.FindAll(".habit-tag-picker__option").Count.Should().Be(2), TimeSpan.FromSeconds(5));

        cut.Find(".habit-tag-picker__search").KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        cut.WaitForAssertion(
            () => cut.FindAll(".habit-tag-picker__option")[0].GetAttribute("aria-selected").Should().Be("true"),
            TimeSpan.FromSeconds(5));

        cut.Find(".habit-tag-picker__search").KeyDown(new KeyboardEventArgs { Key = "Enter" });

        changed.Should().Be("health");
    }

    [Fact]
    public void First_Arrow_Up_Selects_The_Last_Option()
    {
        var habit = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Run",
            Tags = "health,home",
        };
        var cut = _ctx.Render<TagPicker>(parameters => parameters
            .Add(p => p.Habits, [habit])
            .Add(p => p.Dailies, Array.Empty<BoardItem>())
            .Add(p => p.Todos, Array.Empty<BoardItem>()));

        cut.Find(".habit-tag-picker__control").Click();
        cut.WaitForState(() => cut.FindAll(".habit-tag-picker__option").Count > 0, TimeSpan.FromSeconds(5));

        cut.Find(".habit-tag-picker__search").KeyDown(new KeyboardEventArgs { Key = "ArrowUp" });

        cut.WaitForAssertion(
            () => cut.FindAll(".habit-tag-picker__option")[^1].GetAttribute("aria-selected").Should().Be("true"),
            TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Shows_Error_When_Adding_Tag_Exceeds_MaxTagsLength()
    {
        var existingTags = string.Join(",", Enumerable.Range(1, 70).Select(i => $"tag{i:000}"));
        var cut = _ctx.Render<TagPicker>(parameters => parameters
            .Add(p => p.Tags, existingTags)
            .Add(p => p.Habits, Array.Empty<BoardItem>())
            .Add(p => p.Dailies, Array.Empty<BoardItem>())
            .Add(p => p.Todos, Array.Empty<BoardItem>()));

        await cut.Find(".habit-tag-picker__control").ClickAsync();
        await cut.Find(".habit-tag-picker__search").InputAsync("extra-long-tag-that-overflows");
        await cut.InvokeAsync(() => cut.Find(".habit-tag-picker__option").Click());

        cut.Find("[role='alert']").TextContent.Should().Contain(BoardTagUtil.MaxTagsLength.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Removing_A_Chip_Notifies_The_Parent_And_Clears_When_The_Last_One_Goes()
    {
        var changedValues = new List<string>();
        var cut = _ctx.Render<TagPicker>(parameters => parameters
            .Add(p => p.Tags, "alpha,home")
            .Add(p => p.Habits, Array.Empty<BoardItem>())
            .Add(p => p.Dailies, Array.Empty<BoardItem>())
            .Add(p => p.Todos, Array.Empty<BoardItem>())
            .Add(p => p.TagsChanged, EventCallback.Factory.Create<string>(this, value => changedValues.Add(value))));

        cut.FindAll(".habit-tag-chip__text").Select(e => e.TextContent.Trim()).Should().Equal("alpha", "home");

        await cut.FindAll(".habit-tag-chip__remove")[0].ClickAsync();
        changedValues.Should().Equal("home");

        // The parent feeds the new value back, like @bind-Tags in the edit dialogs.
        cut.Render(parameters => parameters.Add(p => p.Tags, "home"));
        cut.FindAll(".habit-tag-chip__text").Select(e => e.TextContent.Trim()).Should().Equal("home");

        await cut.Find(".habit-tag-chip__remove").ClickAsync();
        changedValues.Should().Equal("home", string.Empty);

        cut.Render(parameters => parameters.Add(p => p.Tags, string.Empty));
        cut.FindAll(".habit-tag-chip").Should().BeEmpty();
        cut.Find(".habit-tag-picker__placeholder").TextContent.Should().NotBeEmpty();
    }

    [Fact]
    public async Task EditDialogTags_Shows_The_Actual_Tags_And_Forwards_Removals()
    {
        var changedValues = new List<string>();
        var cut = _ctx.Render<EditDialogTags>(parameters => parameters
            .Add(p => p.Tags, "alpha,home")
            .Add(p => p.Open, true)
            .Add(p => p.TagsChanged, EventCallback.Factory.Create<string>(this, value => changedValues.Add(value))));

        cut.FindAll(".habit-tag-chip__text").Select(e => e.TextContent.Trim()).Should().Equal("alpha", "home");

        await cut.FindAll(".habit-tag-chip__remove")[0].ClickAsync();
        changedValues.Should().Equal("home");

        cut.Render(parameters => parameters.Add(p => p.Tags, "home"));
        cut.FindAll(".habit-tag-chip__text").Select(e => e.TextContent.Trim()).Should().Equal("home");

        await cut.Find(".habit-tag-chip__remove").ClickAsync();
        changedValues.Should().Equal("home", string.Empty);

        cut.Render(parameters => parameters.Add(p => p.Tags, string.Empty));
        cut.FindAll(".habit-tag-chip").Should().BeEmpty();
    }
}
