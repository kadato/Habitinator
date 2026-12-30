#pragma warning disable MUD0012

using App.Shared.RCL.Components;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Bunit;

using FluentAssertions;

using Microsoft.AspNetCore.Components;

using Microsoft.Extensions.DependencyInjection;

using MudBlazor;

using MudBlazor.Services;

using NSubstitute;

namespace App.Shared.RCL.Tests;

public sealed class BoardColumnSelectionTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly IBoardDataService _boardData = Substitute.For<IBoardDataService>();
    private readonly IDialogService _dialogService = Substitute.For<IDialogService>();
    private readonly IUserNotifier _notifier = Substitute.For<IUserNotifier>();
    private readonly IUserTimeZoneService _timeZone = Substitute.For<IUserTimeZoneService>();
    private readonly IUserDateFormatService _dateFormat = Substitute.For<IUserDateFormatService>();
    private readonly IUndoService _undoService = Substitute.For<IUndoService>();
    private readonly IBoardColumnStateStore _columnState = Substitute.For<IBoardColumnStateStore>();
    private readonly IUserPreferencesService _preferences = Substitute.For<IUserPreferencesService>();

    public BoardColumnSelectionTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddSingleton(_boardData);
        _ctx.Services.AddSingleton(_dialogService);
        _ctx.Services.AddSingleton(_notifier);
        _ctx.Services.AddSingleton(_timeZone);
        _ctx.Services.AddSingleton(_dateFormat);
        _ctx.Services.AddSingleton(_undoService);
        _ctx.Services.AddSingleton(_columnState);
        _ctx.Services.AddSingleton(_preferences);
        _ctx.Services.AddSingleton(new GlobalTimerService(new SystemClock()));
        _ctx.Services.AddSingleton<TestUserDayService>();
        _ctx.Services.AddSingleton<IUserDayService>(sp => sp.GetRequiredService<TestUserDayService>());

        _columnState.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardColumnFilterState?>(null));
        _preferences.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(UserPreferences.CreateDefault()));

        _dateFormat.Format(Arg.Any<DateOnly>())
            .Returns(x => ((DateOnly)x[0]!).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));

        _ = _ctx.Render<MudPopoverProvider>();
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public void Selection_Mode_Hides_The_Add_Field()
    {
        var item = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "File taxes",
        };

        var cut = _ctx.Render<BoardColumn>(parameters => parameters
            .Add(p => p.Section, BoardSection.Todo)
            .Add(p => p.Items, [item])
            .Add(p => p.SelectionMode, true));

        cut.FindAll("input[aria-label='Add todo']").Should().BeEmpty();
        cut.FindAll("button[role='checkbox']").Should().ContainSingle();
    }

    [Fact]
    public void Selection_Mode_Forwards_The_Toggled_Item()
    {
        var item = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "File taxes",
        };
        BoardItem? toggled = null;

        var cut = _ctx.Render<BoardColumn>(parameters => parameters
            .Add(p => p.Section, BoardSection.Todo)
            .Add(p => p.Items, [item])
            .Add(p => p.SelectionMode, true)
            .Add(p => p.OnToggleSelection, EventCallback.Factory.Create<BoardItem>(this, value => toggled = value)));

        cut.Find("button[role='checkbox']").Click();

        toggled.Should().NotBeNull();
        toggled.Id.Should().Be(item.Id);
    }

    [Fact]
    public void Selected_Item_Shows_The_Checked_Box()
    {
        var item = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "File taxes",
        };

        var cut = _ctx.Render<BoardColumn>(parameters => parameters
            .Add(p => p.Section, BoardSection.Todo)
            .Add(p => p.Items, [item])
            .Add(p => p.SelectionMode, true)
            .Add(p => p.SelectedIds, new HashSet<Guid> { item.Id }));

        cut.Find("button[role='checkbox']").GetAttribute("aria-checked").Should().Be("true");
        cut.Find(".board-card").ClassList.Should().Contain("board-card--selected");
    }

    [Fact]
    public void Selection_Mode_Shows_Items_Hidden_By_The_Column_Filter()
    {
        var open = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "File taxes",
        };
        var done = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Send the form",
            IsCompleted = true,
        };

        var normal = _ctx.Render<BoardColumn>(parameters => parameters
            .Add(p => p.Section, BoardSection.Todo)
            .Add(p => p.Items, [open, done]));

        normal.FindAll(".board-card").Should().ContainSingle();

        var selecting = _ctx.Render<BoardColumn>(parameters => parameters
            .Add(p => p.Section, BoardSection.Todo)
            .Add(p => p.Items, [open, done])
            .Add(p => p.SelectionMode, true));

        selecting.FindAll(".board-card").Should().HaveCount(2);
        selecting.FindAll(".board-filter-toolbar").Should().BeEmpty();
    }

    [Fact]
    public void Without_Selection_Mode_The_Add_Field_Returns()
    {
        var item = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "File taxes",
        };

        var cut = _ctx.Render<BoardColumn>(parameters => parameters
            .Add(p => p.Section, BoardSection.Todo)
            .Add(p => p.Items, [item]));

        cut.FindAll("input[aria-label='Add todo']").Should().ContainSingle();
        cut.FindAll("button[role='checkbox']").Should().BeEmpty();
    }
}
