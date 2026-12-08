using System.Text.Json;

using App.Shared.RCL.Components;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Bunit;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using MudBlazor;
using MudBlazor.Services;

using NSubstitute;

namespace App.Shared.RCL.Tests;

public sealed class AiAssistantDrawerLayoutTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly IUserPreferencesService _preferences = Substitute.For<IUserPreferencesService>();
    private readonly IAiAssistantService _aiService = Substitute.For<IAiAssistantService>();
    private readonly IBoardDataService _boardData = Substitute.For<IBoardDataService>();
    private readonly IRemoteBoardRefreshService _remoteRefresh = Substitute.For<IRemoteBoardRefreshService>();
    private readonly IBoardSyncStatus _boardSync = Substitute.For<IBoardSyncStatus>();
    private readonly IClientSessionProvider _clientSession = Substitute.For<IClientSessionProvider>();
    private readonly BoardUiSessionState _sessionState = new();

    public AiAssistantDrawerLayoutTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddSingleton(_sessionState);
        _ctx.Services.AddSingleton(_preferences);
        _ctx.Services.AddSingleton<TestUserDayService>();
        _ctx.Services.AddSingleton<IUserDayService>(sp => sp.GetRequiredService<TestUserDayService>());
        _ctx.Services.AddSingleton(_aiService);
        _ctx.Services.AddSingleton(_boardData);
        _ctx.Services.AddSingleton(_remoteRefresh);
        _ctx.Services.AddSingleton(_boardSync);
        _ctx.Services.AddSingleton(_clientSession);
        _clientSession.Email.Returns("drawer-tests@example.com");

        var prefs = UserPreferences.CreateDefault();
        prefs.Ai.Enabled = true;
        prefs.Ai.Model = "muse-spark-1.3-contributor";
        _preferences.GetAsync(Arg.Any<CancellationToken>()).Returns(prefs);
        _boardData.GetSnapshotAsync(Arg.Any<CancellationToken>())
            .Returns(new BoardSnapshot([], [], []));

        _sessionState.IsAiDrawerOpen = true;

        _ = _ctx.Render<MudPopoverProvider>();
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public void Closed_drawer_mounts_its_content_on_first_open()
    {
        _sessionState.IsAiDrawerOpen = false;
        var cut = _ctx.Render<AiAssistantDrawer>();
        cut.FindAll(".ai-drawer-container").Should().BeEmpty();

        _sessionState.SetAiDrawer(true);

        cut.WaitForElement(".ai-drawer-container");
        cut.Find(".ai-text-field textarea").Should().NotBeNull();
    }

    [Fact]
    public void Header_Pill_Shows_Full_Model_Name_Without_Brand_Label()
    {
        var cut = _ctx.Render<AiAssistantDrawer>();

        var pillName = cut.WaitForElement(".ai-model-pill__name");
        pillName.TextContent.Trim().Should().Be("Muse Spark 1.3 Contributor");

        cut.FindAll(".ai-header-title").Should().BeEmpty(
            "the Habitinator AI label was removed so the dropdown uses all header space");
    }

    [Fact]
    public void Disabled_AI_Blocks_The_Composer_Up_Front()
    {
        var prefs = UserPreferences.CreateDefault();
        prefs.Ai.Enabled = false;
        _preferences.GetAsync(Arg.Any<CancellationToken>()).Returns(prefs);

        var cut = _ctx.Render<AiAssistantDrawer>();

        cut.WaitForState(() => cut.Markup.Contains("AI is off"), TimeSpan.FromSeconds(5));
        cut.Find(".ai-text-field textarea").HasAttribute("disabled").Should().BeTrue();
        cut.Find(".ai-send-btn").HasAttribute("disabled").Should().BeTrue();
    }

    [Fact]
    public void Missing_Key_Shows_A_Setup_Card_But_Keeps_The_Composer_Usable()
    {
        var prefs = UserPreferences.CreateDefault();
        prefs.Ai.Enabled = true;
        prefs.Ai.ApiKeyConfigured = false;
        _preferences.GetAsync(Arg.Any<CancellationToken>()).Returns(prefs);

        var cut = _ctx.Render<AiAssistantDrawer>();

        cut.WaitForState(() => cut.Markup.Contains("No API key saved"), TimeSpan.FromSeconds(5));
        cut.Find(".ai-text-field textarea").HasAttribute("disabled").Should().BeFalse();
    }

    [Fact]
    public void Assistant_Bubble_Has_No_Meta_Row_Model_Shown_Once_In_Header()
    {
        var cut = _ctx.Render<AiAssistantDrawer>();
        cut.WaitForElement(".ai-message-bubble");

        cut.FindAll(".ai-bubble-header").Should().BeEmpty("the per-message header was removed");
        cut.FindAll(".ai-bubble-model-pill").Should().BeEmpty("the model is shown once in the drawer header");
        cut.Find(".ai-rendered-markdown").Should().NotBeNull("the reply text still renders");

        var headerPill = cut.Find(".ai-model-pill__name");
        headerPill.TextContent.Trim().Should().Be("Muse Spark 1.3 Contributor");
    }

    [Fact]
    public async Task Message_Actions_Carry_Hidden_By_Default_Class()
    {
        _aiService.StreamChatAsync(Arg.Any<AiChatRequest>(), Arg.Any<CancellationToken>())
            .Returns(System.Linq.AsyncEnumerable.Empty<AiChatStreamEvent>());

        var cut = _ctx.Render<AiAssistantDrawer>();
        await cut.WaitForElementAsync(".ai-message-bubble");

        await cut.Find(".ai-text-field textarea").InputAsync("Hello");
        await cut.Find(".ai-send-btn").ClickAsync();
        await cut.WaitForAssertionAsync(() => cut.FindAll(".ai-message--user").Should().HaveCount(1),
            TimeSpan.FromSeconds(5));

        var actionBars = cut.FindAll(".ai-message > .ai-message-actions");
        actionBars.Should().HaveCount(3, "greeting, user message, and reply each carry one action bar");
        cut.FindAll(".ai-message-bubble .ai-message-actions").Should().BeEmpty(
            "action bars live below the bubble, never over tiny message text");
    }

    [Fact]
    public async Task Boot_Restore_Replaces_Prerender_Greeting_With_Stored_History()
    {
        // Server prerendering has no local storage, so the drawer boots with
        // the greeting. Once the interactive runtime answers, stored threads
        // load and replace the greeting. The newest thread becomes active.
        // The test throws from storage to simulate prerendering with no browser runtime.
        var getItem = _ctx.JSInterop.Setup<string?>("localStorage.getItem", _ => true);
        getItem.SetException(new InvalidOperationException("no browser runtime during prerender"));
        var cut = _ctx.Render<AiAssistantDrawer>();
        await cut.WaitForAssertionAsync(() => cut.FindAll(".ai-message--assistant").Should().HaveCount(1),
            TimeSpan.FromSeconds(5));

        // From here on storage answers. The interactive runtime takes over.
        getItem.SetResult(StoredJson(
            ("old-thread", "Old", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), "old question"),
            ("new-thread", "New", new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), "newer question")));
        cut.Render();

        await cut.WaitForAssertionAsync(() =>
        {
            cut.FindAll(".ai-message--user").Should().HaveCount(1);
            cut.Find(".ai-message--user").TextContent.Should().Contain("newer question");
        }, TimeSpan.FromSeconds(5));
        cut.Markup.Should().NotContain("Hi! I can help plan", "the prerender greeting is replaced, not kept");
        cut.Markup.Should().NotContain("old question", "the newest stored thread becomes active");

        cut.Render();
        await cut.WaitForAssertionAsync(() => cut.FindAll(".ai-message--user").Should().HaveCount(1),
            TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Header_Delete_Is_Disabled_While_Only_One_Chat_Exists()
    {
        var cut = _ctx.Render<AiAssistantDrawer>();

        var delete = cut.WaitForElement("button[aria-label='Delete current chat']");

        delete.HasAttribute("disabled").Should().BeTrue(
            "the last chat cannot be deleted, only cleared from the overflow menu");
    }

    [Fact]
    public async Task Thread_Chip_Delete_Removes_That_Chat_Only()
    {
        var getItem = _ctx.JSInterop.Setup<string?>("localStorage.getItem", _ => true);
        getItem.SetResult(StoredJson(
            ("old-thread", "Old", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), "old question"),
            ("new-thread", "New", new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), "newer question")));
        var setItem = _ctx.JSInterop.SetupVoid("localStorage.setItem", _ => true);
        setItem.SetVoidResult();

        var cut = _ctx.Render<AiAssistantDrawer>();
        await cut.WaitForAssertionAsync(
            () => cut.FindAll(".ai-thread-chip-group").Should().HaveCount(2),
            TimeSpan.FromSeconds(5));

        // Find and click inside InvokeAsync so a pending render cannot invalidate
        // the handler id between the lookup and the click.
        await cut.InvokeAsync(() =>
            cut.FindAll(".ai-thread-chip-group .mud-chip")
                .Single(chip => chip.TextContent.Trim() == "New")
                .Click());
        await cut.WaitForAssertionAsync(
            () => cut.Markup.Should().Contain("newer question"),
            TimeSpan.FromSeconds(5));

        await cut.InvokeAsync(() =>
            cut.FindAll(".ai-thread-chip-delete")
                .Single(button => button.GetAttribute("aria-label") == "Delete chat Old")
                .Click());

        await cut.WaitForAssertionAsync(
            () => cut.FindAll(".ai-thread-chip-group").Should().BeEmpty(),
            TimeSpan.FromSeconds(5));
        cut.Markup.Should().Contain("newer question", "only the non-active chat is deleted");

        await cut.WaitForAssertionAsync(
            () => string.Join("|", setItem.Invocations.Last().Arguments).Should().NotContain("old-thread"),
            TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Header_Delete_Removes_The_Active_Chat()
    {
        var getItem = _ctx.JSInterop.Setup<string?>("localStorage.getItem", _ => true);
        getItem.SetResult(StoredJson(
            ("old-thread", "Old", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), "old question"),
            ("new-thread", "New", new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), "newer question")));

        var cut = _ctx.Render<AiAssistantDrawer>();
        await cut.WaitForAssertionAsync(
            () => cut.FindAll(".ai-thread-chip-group").Should().HaveCount(2),
            TimeSpan.FromSeconds(5));

        var newChip = cut.FindAll(".ai-thread-chip-group .mud-chip")
            .Single(chip => chip.TextContent.Trim() == "New");
        await newChip.ClickAsync();
        await cut.WaitForAssertionAsync(
            () => cut.Markup.Should().Contain("newer question"),
            TimeSpan.FromSeconds(5));

        await cut.Find("button[aria-label='Delete current chat']").ClickAsync();

        await cut.WaitForAssertionAsync(() =>
        {
            cut.FindAll(".ai-thread-chip-group").Should().BeEmpty();
            cut.Markup.Should().Contain("old question", "the remaining chat becomes active");
            cut.Markup.Should().NotContain("newer question");
        }, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Composer_Explains_What_The_Assistant_Can_Do()
    {
        var cut = _ctx.Render<AiAssistantDrawer>();

        var note = cut.WaitForElement(".ai-capability-note");
        note.TextContent.Should().Contain("edits only what you ask");
        note.TextContent.Should().Contain("Never deletes");
        cut.Markup.Should().NotContain("Safe tools");
    }

    [Fact]
    public async Task Help_command_replies_locally_without_the_provider()
    {
        var cut = _ctx.Render<AiAssistantDrawer>();
        await cut.WaitForElementAsync(".ai-text-field textarea");
        await cut.Find(".ai-text-field textarea").InputAsync("/help");
        await cut.Find(".ai-send-btn").ClickAsync();

        await cut.WaitForAssertionAsync(
            () => cut.Markup.Should().Contain("Try /plan, /review, /suggest, /retro, /week, or /timer"),
            TimeSpan.FromSeconds(5));
        _aiService.DidNotReceive().StreamChatAsync(Arg.Any<AiChatRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("/plan", "Plan my day based on today dailies and active todos.")]
    [InlineData("/review", "Review what dailies and todos are left for today, including overdue.")]
    [InlineData("/suggest", "Suggest 3 positive daily habits for better focus and health.")]
    [InlineData("/retro", "Review yesterday's dailies. Use list_activity_events for yesterday")]
    [InlineData("/week", "Use get_activity_overview and list_activity_events for the past 7 days.")]
    [InlineData("/timer", "Show my timer summary and focus minutes.")]
    public async Task Slash_commands_expand_before_the_request(string command, string expectedPrefix)
    {
        AiChatRequest? captured = null;
        _aiService.StreamChatAsync(Arg.Do<AiChatRequest>(request => captured = request), Arg.Any<CancellationToken>())
            .Returns(StreamEvents(new AiChatStreamEvent { Type = "done" }));

        var cut = _ctx.Render<AiAssistantDrawer>();
        await cut.WaitForElementAsync(".ai-text-field textarea");
        await cut.Find(".ai-text-field textarea").InputAsync(command);
        await cut.Find(".ai-send-btn").ClickAsync();

        await cut.WaitForAssertionAsync(() => captured.Should().NotBeNull(), TimeSpan.FromSeconds(5));
        captured!.Messages.Should().Contain(message =>
            message.Role == "user"
            && message.Content != null
            && message.Content.StartsWith(expectedPrefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Provider_error_event_renders_an_error_bubble()
    {
        _aiService.StreamChatAsync(Arg.Any<AiChatRequest>(), Arg.Any<CancellationToken>())
            .Returns(StreamEvents(new AiChatStreamEvent { Type = "error", Error = "provider exploded" }));

        var cut = _ctx.Render<AiAssistantDrawer>();
        await cut.WaitForElementAsync(".ai-text-field textarea");
        await cut.Find(".ai-text-field textarea").InputAsync("hello");
        await cut.Find(".ai-send-btn").ClickAsync();

        await cut.WaitForAssertionAsync(
            () => cut.Markup.Should().Contain("⚠️ provider exploded"),
            TimeSpan.FromSeconds(5));
        cut.FindAll(".ai-message--assistant").Should().HaveCountGreaterThanOrEqualTo(2, "the greeting and the failed reply stay visible");
        cut.Find(".hab-visually-hidden").TextContent.Should().Contain("provider exploded");
    }

    [Fact]
    public async Task Tool_events_render_the_board_action_card()
    {
        _aiService.StreamChatAsync(Arg.Any<AiChatRequest>(), Arg.Any<CancellationToken>())
            .Returns(StreamEvents(
                new AiChatStreamEvent
                {
                    Type = "tool_end",
                    ToolExecution = new AiToolExecution
                    {
                        ToolName = "create_item",
                        Arguments = "{\"title\":\"Walk\"}",
                        Result = "Created item",
                        IsSuccess = true
                    }
                },
                new AiChatStreamEvent { Type = "delta", Text = "Done." },
                new AiChatStreamEvent { Type = "done" }));

        var cut = _ctx.Render<AiAssistantDrawer>();
        await cut.WaitForElementAsync(".ai-text-field textarea");
        await cut.Find(".ai-text-field textarea").InputAsync("add a walk");
        await cut.Find(".ai-send-btn").ClickAsync();

        await cut.WaitForAssertionAsync(
            () => cut.FindAll(".ai-tools-card").Should().ContainSingle(),
            TimeSpan.FromSeconds(5));
        cut.Markup.Should().Contain("Board actions (1)");
        cut.Markup.Should().Contain("create_item");
        cut.Markup.Should().Contain("Created item");
    }

    [Fact]
    public async Task Pending_bulk_archive_confirms_from_the_tool_card()
    {
        var tool = new AiToolExecution
        {
            ToolName = "bulk_archive",
            Arguments = "{\"itemIds\":[]}",
            Result = "Confirmation required: archiving 6 items has not happened.",
            ConfirmationToken = "signed-token",
            ConfirmationPrompt = "Archive 6 items?",
            IsSuccess = true
        };
        _aiService.StreamChatAsync(Arg.Any<AiChatRequest>(), Arg.Any<CancellationToken>())
            .Returns(StreamEvents(
                new AiChatStreamEvent { Type = "tool_end", ToolExecution = tool },
                new AiChatStreamEvent { Type = "delta", Text = "Please confirm the archive." },
                new AiChatStreamEvent { Type = "done" }));
        _aiService.ConfirmBulkArchiveAsync(Arg.Any<AiBulkArchiveConfirmRequest>(), Arg.Any<CancellationToken>())
            .Returns(new AiBulkArchiveConfirmResponse
            {
                Success = true,
                ArchivedCount = 6,
                Titles = ["One", "Two", "Three", "Four", "Five", "Six"]
            });

        var cut = _ctx.Render<AiAssistantDrawer>();
        await cut.WaitForElementAsync(".ai-text-field textarea");
        await cut.Find(".ai-text-field textarea").InputAsync("archive six to-dos");
        await cut.Find(".ai-send-btn").ClickAsync();

        await cut.WaitForAssertionAsync(
            () => cut.Markup.Should().Contain("Archive 6 items?"),
            TimeSpan.FromSeconds(5));
        var confirm = cut.FindAll("button").First(button => button.TextContent.Contains("Confirm archive", StringComparison.Ordinal));

        await confirm.ClickAsync();

        await cut.WaitForAssertionAsync(
            () => cut.Markup.Should().Contain("Archived 6 items"),
            TimeSpan.FromSeconds(5));
        await _aiService.Received(1).ConfirmBulkArchiveAsync(
            Arg.Is<AiBulkArchiveConfirmRequest>(request => request.Token == "signed-token"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Storage_failure_does_not_block_sending()
    {
        _ctx.JSInterop.Setup<string?>("localStorage.getItem", _ => true)
            .SetException(new InvalidOperationException("no storage"));
        _ctx.JSInterop.SetupVoid("localStorage.setItem", _ => true)
            .SetException(new InvalidOperationException("no storage"));
        _aiService.StreamChatAsync(Arg.Any<AiChatRequest>(), Arg.Any<CancellationToken>())
            .Returns(StreamEvents(
                new AiChatStreamEvent { Type = "delta", Text = "chat still works" },
                new AiChatStreamEvent { Type = "done" }));

        var cut = _ctx.Render<AiAssistantDrawer>();
        await cut.WaitForElementAsync(".ai-text-field textarea");
        await cut.Find(".ai-text-field textarea").InputAsync("hello");
        await cut.Find(".ai-send-btn").ClickAsync();

        await cut.WaitForAssertionAsync(
            () => cut.Markup.Should().Contain("chat still works"),
            TimeSpan.FromSeconds(5));
        cut.FindAll(".ai-message--user").Should().ContainSingle();
    }

    [Fact]
    public async Task Pending_prompt_does_not_send_when_ai_is_disabled()
    {
        var prefs = UserPreferences.CreateDefault();
        prefs.Ai.Enabled = false;
        _preferences.GetAsync(Arg.Any<CancellationToken>()).Returns(prefs);
        _sessionState.SetAiDrawer(false);
        var cut = _ctx.Render<AiAssistantDrawer>();

        _sessionState.PendingAiPrompt = "My goal is: Read every morning";
        _sessionState.AutoSendPendingAiPrompt = true;
        await cut.InvokeAsync(() => _sessionState.SetAiDrawer(true));

        await cut.WaitForAssertionAsync(() =>
        {
            cut.Markup.Should().Contain("Turn on AI in Settings");
            _sessionState.PendingAiPrompt.Should().BeNull();
        }, TimeSpan.FromSeconds(5));
        _aiService.DidNotReceive().StreamChatAsync(Arg.Any<AiChatRequest>(), Arg.Any<CancellationToken>());
    }

    private static async IAsyncEnumerable<AiChatStreamEvent> StreamEvents(params AiChatStreamEvent[] events)
    {
        foreach (var evt in events)
        {
            yield return evt;
        }

        await Task.Yield();
    }

    private static string StoredJson(params (string Id, string Title, DateTime UpdatedAt, string Question)[] threads) =>
        JsonSerializer.Serialize(threads.Select(t => new
        {
            t.Id,
            t.Title,
            t.UpdatedAt,
            Messages = new[]
            {
                new
                {
                    Role = "user",
                    Content = t.Question,
                    Model = (string?)null,
                    ToolCallId = (string?)null,
                    Name = (string?)null,
                    ToolCalls = (object?)null
                }
            }
        }));
}
