#pragma warning disable MUD0012

using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Bunit;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using MudBlazor;
using MudBlazor.Services;

using NSubstitute;

namespace App.Shared.RCL.Tests;

public sealed class BulkSelectionDialogTests : IAsyncDisposable
{
    private static readonly string[] WorkAndHealth = ["work", "health"];
    private static readonly string[] WorkOnly = ["work"];
    private readonly BunitContext _ctx = new();
    private readonly IUserDateFormatService _dateFormat = Substitute.For<IUserDateFormatService>();

    public BulkSelectionDialogTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddSingleton(_dateFormat);
        _dateFormat.Format(Arg.Any<DateOnly>())
            .Returns(x => ((DateOnly)x[0]!).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        _ = _ctx.Render<MudPopoverProvider>();
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public async Task Bulk_Tag_Dialog_Requires_A_Tag()
    {
        var provider = _ctx.Render<MudDialogProvider>();
        var dialogs = _ctx.Services.GetRequiredService<IDialogService>();
        var reference = await dialogs.ShowAsync<BulkTagDialog>(
            string.Empty,
            new DialogParameters<BulkTagDialog>
            {
                { x => x.KnownTags, WorkAndHealth },
                { x => x.ItemCount, 3 }
            });
        provider.Render();

        await ClickAsync(provider, "Add tags");

        provider.Markup.Should().Contain("Enter at least one tag.");
        // The dialog is still open because Submit failed validation.
        provider.FindAll(".hab-modal").Should().ContainSingle();

        await ClickAsync(provider, "Cancel");
        var result = await reference.Result;
        ArgumentNullException.ThrowIfNull(result);
        result.Canceled.Should().BeTrue("Cancel was clicked after the failed submit");
    }

    [Fact]
    public async Task Bulk_Tag_Dialog_Rejects_Tags_Over_The_Total_Length()
    {
        var provider = _ctx.Render<MudDialogProvider>();
        var dialogs = _ctx.Services.GetRequiredService<IDialogService>();
        await dialogs.ShowAsync<BulkTagDialog>(
            string.Empty,
            new DialogParameters<BulkTagDialog>
            {
                { x => x.KnownTags, WorkAndHealth },
                { x => x.ItemCount, 2 }
            });
        provider.Render();

        var input = provider.FindComponent<MudTextField<string>>();
        var tags = $"{new string('a', 300)}, {new string('b', 300)}";
        await provider.InvokeAsync(() => input.Instance.ValueChanged.InvokeAsync(tags));

        await ClickAsync(provider, "Add tags");

        provider.Markup.Should().Contain($"Tags can be at most {BoardTagUtil.MaxTagsLength} characters in total.");
        provider.FindAll(".hab-modal").Should().ContainSingle();
    }

    [Fact]
    public async Task Bulk_Tag_Dialog_Returns_The_Add_Choice()
    {
        var provider = _ctx.Render<MudDialogProvider>();
        var dialogs = _ctx.Services.GetRequiredService<IDialogService>();
        var reference = await dialogs.ShowAsync<BulkTagDialog>(
            string.Empty,
            new DialogParameters<BulkTagDialog>
            {
                { x => x.KnownTags, WorkAndHealth },
                { x => x.ItemCount, 2 }
            });
        provider.Render();

        var input = provider.FindComponent<MudTextField<string>>();
        await provider.InvokeAsync(() => input.Instance.ValueChanged.InvokeAsync("work, health"));

        await ClickAsync(provider, "Add tags");

        var result = await reference.Result;
        ArgumentNullException.ThrowIfNull(result);
        var choice = result.Data.Should().BeOfType<BulkTagChoice>().Subject;
        choice.Mode.Should().Be(BulkTagMode.Add);
        choice.Tags.Should().Equal("work", "health");
    }

    [Fact]
    public async Task Bulk_Tag_Dialog_Supports_Remove_And_Known_Tag_Chips()
    {
        var provider = _ctx.Render<MudDialogProvider>();
        var dialogs = _ctx.Services.GetRequiredService<IDialogService>();
        var reference = await dialogs.ShowAsync<BulkTagDialog>(
            string.Empty,
            new DialogParameters<BulkTagDialog>
            {
                { x => x.KnownTags, WorkOnly },
                { x => x.ItemCount, 1 }
            });
        provider.Render();

        var chip = provider.FindAll(".mud-chip").Single(c => c.TextContent.Contains("work"));
        await chip.ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        await ClickAsync(provider, "Remove");
        await ClickAsync(provider, "Remove tags");

        var result = await reference.Result;
        ArgumentNullException.ThrowIfNull(result);
        var choice = result.Data.Should().BeOfType<BulkTagChoice>().Subject;
        choice.Mode.Should().Be(BulkTagMode.Remove);
        choice.Tags.Should().Equal("work");
    }

    [Fact]
    public async Task Bulk_Due_Date_Dialog_Needs_A_Choice_Before_Apply()
    {
        var provider = _ctx.Render<MudDialogProvider>();
        var dialogs = _ctx.Services.GetRequiredService<IDialogService>();
        var reference = await dialogs.ShowAsync<BulkDueDateDialog>(
            string.Empty,
            new DialogParameters<BulkDueDateDialog>
            {
                { x => x.ItemCount, 2 },
                { x => x.Today, new DateOnly(2026, 11, 29) }
            });
        provider.Render();

        var apply = provider.FindAll("button").Single(b => b.TextContent.Trim() == "Apply");
        apply.HasAttribute("disabled").Should().BeTrue();

        await ClickAsync(provider, "Tomorrow");
        apply = provider.FindAll("button").Single(b => b.TextContent.Trim() == "Apply");
        apply.HasAttribute("disabled").Should().BeFalse();

        await apply.ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        var result = await reference.Result;
        ArgumentNullException.ThrowIfNull(result);
        var choice = result.Data.Should().BeOfType<BulkDueDateChoice>().Subject;
        choice.DueDate.Should().Be(new DateOnly(2026, 11, 30));
    }

    [Fact]
    public async Task Bulk_Due_Date_Dialog_Can_Clear_The_Date()
    {
        var provider = _ctx.Render<MudDialogProvider>();
        var dialogs = _ctx.Services.GetRequiredService<IDialogService>();
        var reference = await dialogs.ShowAsync<BulkDueDateDialog>(
            string.Empty,
            new DialogParameters<BulkDueDateDialog>
            {
                { x => x.ItemCount, 1 },
                { x => x.Today, new DateOnly(2026, 11, 29) }
            });
        provider.Render();

        await ClickAsync(provider, "No due date");
        await ClickAsync(provider, "Apply");

        var result = await reference.Result;
        ArgumentNullException.ThrowIfNull(result);
        var choice = result.Data.Should().BeOfType<BulkDueDateChoice>().Subject;
        choice.DueDate.Should().BeNull();
    }

    [Fact]
    public async Task Bulk_Move_Dialog_Returns_The_Chosen_Section()
    {
        var provider = _ctx.Render<MudDialogProvider>();
        var dialogs = _ctx.Services.GetRequiredService<IDialogService>();
        var reference = await dialogs.ShowAsync<BulkMoveDialog>(
            string.Empty,
            new DialogParameters<BulkMoveDialog>
            {
                { x => x.ItemCount, 2 },
                { x => x.HabitCount, 2 },
                { x => x.DailyCount, 0 },
                { x => x.TodoCount, 0 }
            });
        provider.Render();

        await ClickAsync(provider, "Move to dailies");

        var result = await reference.Result;
        ArgumentNullException.ThrowIfNull(result);
        result.Data.Should().BeOfType<BulkMoveChoice>().Subject.TargetSection.Should().Be(BoardSection.Daily);
    }

    [Fact]
    public async Task Bulk_Move_Dialog_Disables_The_Current_Section()
    {
        var provider = _ctx.Render<MudDialogProvider>();
        var dialogs = _ctx.Services.GetRequiredService<IDialogService>();
        await dialogs.ShowAsync<BulkMoveDialog>(
            string.Empty,
            new DialogParameters<BulkMoveDialog>
            {
                { x => x.ItemCount, 2 },
                { x => x.HabitCount, 2 },
                { x => x.DailyCount, 0 },
                { x => x.TodoCount, 0 }
            });
        provider.Render();

        var habits = provider.FindAll("button").First(b => b.TextContent.Contains("Move to habits", StringComparison.Ordinal));
        habits.HasAttribute("disabled").Should().BeTrue();
        var dailies = provider.FindAll("button").First(b => b.TextContent.Contains("Move to dailies", StringComparison.Ordinal));
        dailies.HasAttribute("disabled").Should().BeFalse();
    }

    private static async Task ClickAsync(IRenderedComponent<MudDialogProvider> provider, string text)
    {
        var button = provider.FindAll("button").First(b => b.TextContent.Trim().Contains(text, StringComparison.Ordinal));
        await provider.InvokeAsync(() => button.Click());
    }
}
