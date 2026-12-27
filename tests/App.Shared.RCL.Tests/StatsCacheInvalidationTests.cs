#pragma warning disable IDE0005 // IDE0005 for JsonContent global using false positive where analyzer flags System.Net.Http.Json as unnecessary though required
using System.Net;
using System.Net.Http.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Remote;

using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

namespace App.Shared.RCL.Tests;

public sealed class StatsCacheInvalidationTests
{
    private static IHttpClientFactory CreateFactory(HttpResponseMessage response)
    {
        var mockHandler = new MockHttpMessageHandler(response);
        var client = new HttpClient(mockHandler) { BaseAddress = new Uri("http://localhost/") };
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(client);
        return factory;
    }

    private sealed class MockHttpMessageHandler : HttpMessageHandler
    {
        private readonly HttpResponseMessage _response;
        public MockHttpMessageHandler(HttpResponseMessage response)
        {
            _response = response;
        }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(_response);
    }

    private static BoardItem SampleItem(BoardSection section, Guid id, string title = "Test") =>
        section switch
        {
            BoardSection.Habit => new HabitItem
            {
                Id = id,
                Title = title,
                CreatedAtUtc = DateTimeOffset.UtcNow,
                ServerUpdatedAtUtc = DateTimeOffset.UtcNow
            },
            BoardSection.Daily => new DailyItem
            {
                Id = id,
                Title = title,
                CreatedAtUtc = DateTimeOffset.UtcNow,
                ServerUpdatedAtUtc = DateTimeOffset.UtcNow
            },
            _ => new TodoItem
            {
                Id = id,
                Title = title,
                CreatedAtUtc = DateTimeOffset.UtcNow,
                ServerUpdatedAtUtc = DateTimeOffset.UtcNow
            }
        };

    private static async Task AssertMutationInvalidatesStatsCacheAsync(
        BoardSection section,
        Func<RemoteBoardDataService, BoardItem, Task> mutate,
        bool includeResponseItem = true)
    {
        var stats = Substitute.For<IActivityStatisticsReader>();
        var item = SampleItem(section, Guid.NewGuid());
        var response = new HttpResponseMessage(HttpStatusCode.OK);
        if (includeResponseItem)
        {
            response.Content = JsonContent.Create(item, options: JsonDefaults.Api);
        }
        var factory = CreateFactory(response);
        var service = new RemoteBoardDataService(factory, stats);

        await mutate(service, item);

        stats.Received(1).InvalidateCache();
    }

    [Fact]
    public Task CreateItem_InvalidatesStatsCache() =>
        AssertMutationInvalidatesStatsCacheAsync(BoardSection.Habit, (service, item) =>
            service.CreateItemAsync(BoardSection.Habit, "Test", item.Id, Guid.NewGuid()));

    [Fact]
    public async Task GetItem_Does_Not_InvalidateStatsCache()
    {
        var stats = Substitute.For<IActivityStatisticsReader>();
        var item = SampleItem(BoardSection.Habit, Guid.NewGuid());
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(item, options: JsonDefaults.Api) };
        var factory = CreateFactory(response);
        var service = new RemoteBoardDataService(factory, stats);

        await service.GetItemAsync(item.Id);

        stats.DidNotReceive().InvalidateCache();
    }

    [Fact]
    public Task ToggleDaily_InvalidatesStatsCache() =>
        AssertMutationInvalidatesStatsCacheAsync(BoardSection.Daily, (service, item) =>
            service.ToggleItemAsync(BoardSection.Daily, item.Id, Guid.NewGuid(), DateTimeOffset.UtcNow));

    [Fact]
    public Task ToggleTodo_InvalidatesStatsCache() =>
        AssertMutationInvalidatesStatsCacheAsync(BoardSection.Todo, (service, item) =>
            service.ToggleItemAsync(BoardSection.Todo, item.Id, Guid.NewGuid(), DateTimeOffset.UtcNow));

    [Fact]
    public Task CompleteDailyForDate_InvalidatesStatsCache() =>
        AssertMutationInvalidatesStatsCacheAsync(BoardSection.Daily, (service, item) =>
            service.CompleteDailyForDateAsync(item.Id, DateOnly.FromDateTime(DateTime.UtcNow), Guid.NewGuid(), DateTimeOffset.UtcNow));

    [Fact]
    public Task IncrementHabitPlus_InvalidatesStatsCache() =>
        AssertMutationInvalidatesStatsCacheAsync(BoardSection.Habit, (service, item) =>
            service.IncrementHabitPlusAsync(item.Id, Guid.NewGuid(), DateTimeOffset.UtcNow));

    [Fact]
    public Task IncrementHabitMinus_InvalidatesStatsCache() =>
        AssertMutationInvalidatesStatsCacheAsync(BoardSection.Habit, (service, item) =>
            service.IncrementHabitMinusAsync(item.Id, Guid.NewGuid(), DateTimeOffset.UtcNow));

    [Fact]
    public Task UpdateHabit_InvalidatesStatsCache() =>
        AssertMutationInvalidatesStatsCacheAsync(BoardSection.Habit, (service, item) =>
            service.UpdateHabitAsync(item.Id, new UpdateHabitArgs("New", null, null, true, true, HabitResetPeriod.Daily, 1, 0, null, null), Guid.NewGuid(), DateTimeOffset.UtcNow));

    [Fact]
    public Task Archive_InvalidatesStatsCache() =>
        AssertMutationInvalidatesStatsCacheAsync(BoardSection.Habit, (service, item) =>
            service.ArchiveItemAsync(BoardSection.Habit, item.Id, Guid.NewGuid(), DateTimeOffset.UtcNow));

    [Fact]
    public Task Delete_InvalidatesStatsCache() =>
        AssertMutationInvalidatesStatsCacheAsync(BoardSection.Todo, (service, item) =>
            service.DeleteItemAsync(BoardSection.Todo, item.Id, Guid.NewGuid(), DateTimeOffset.UtcNow),
            includeResponseItem: false);

    [Fact]
    public Task Unarchive_InvalidatesStatsCache() =>
        AssertMutationInvalidatesStatsCacheAsync(BoardSection.Daily, (service, item) =>
            service.UnarchiveItemAsync(BoardSection.Daily, item.Id, Guid.NewGuid(), DateTimeOffset.UtcNow));

    [Fact]
    public Task UpdateDaily_InvalidatesStatsCache() =>
        AssertMutationInvalidatesStatsCacheAsync(BoardSection.Daily, (service, item) =>
            service.UpdateDailyAsync(item.Id, new UpdateDailyArgs("New Daily", null, null, DateOnly.FromDateTime(DateTime.UtcNow), DailyRepeatType.Daily, 1, null, 0, null), Guid.NewGuid(), DateTimeOffset.UtcNow));

    [Fact]
    public Task UpdateTodo_InvalidatesStatsCache() =>
        AssertMutationInvalidatesStatsCacheAsync(BoardSection.Todo, (service, item) =>
            service.UpdateTodoAsync(item.Id, new UpdateTodoArgs("New Todo", null, null, null, null, null, null), Guid.NewGuid(), DateTimeOffset.UtcNow));

    private static async Task AssertTimerSessionInvalidatesStatsCacheAsync(
        Action<GlobalTimerService> configureTimer,
        TimeSpan duration)
    {
        var stats = Substitute.For<IActivityStatisticsReader>();
        var boardData = Substitute.For<IBoardDataService>();
        boardData.GetSnapshotAsync(Arg.Any<CancellationToken>()).Returns(new BoardSnapshot([], [], []));
        var activityLog = Substitute.For<IUserActivityLogService>();
        var remoteRefresh = Substitute.For<IRemoteBoardRefreshService>();
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        var timer = new GlobalTimerService(clock);
        configureTimer(timer);
        var service = new TimerSessionLogService(timer, boardData, activityLog, remoteRefresh, stats);

        await service.LogStoppedSessionAsync(duration);

        // Timer path invalidates via activity log and directly
        await activityLog.Received().LogTimerSessionAsync(Arg.Any<TimeSpan>(), Arg.Any<Guid?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        stats.Received().InvalidateCache();
    }

    [Fact]
    public Task TimerSession_Pomodoro_InvalidatesStatsCache() =>
        AssertTimerSessionInvalidatesStatsCacheAsync(
            timer => timer.SelectTarget("Habit", "Test Habit", Guid.NewGuid()),
            TimeSpan.FromMinutes(25));

    [Fact]
    public Task TimerSession_Stopwatch_InvalidatesStatsCache() =>
        AssertTimerSessionInvalidatesStatsCacheAsync(_ => { }, TimeSpan.FromMinutes(5));

    [Fact]
    public async Task Undo_InvalidatesStatsCacheViaBoard()
    {
        var stats = Substitute.For<IActivityStatisticsReader>();
        var factory = CreateFactory(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(SampleItem(BoardSection.Habit, Guid.NewGuid()), options: JsonDefaults.Api) });
        var board = new RemoteBoardDataService(factory, stats);
        var undo = new UndoService(Substitute.For<MudBlazor.ISnackbar>(), Substitute.For<INotificationSettingsService>(), Substitute.For<INotificationSettingsRules>(), NullLogger<UndoService>.Instance);
        // Register an undo that does a board increment which invalidates
        var itemId = Guid.NewGuid();
        undo.RegisterUndo("Test", async () => { await board.IncrementHabitPlusAsync(itemId, Guid.NewGuid(), DateTimeOffset.UtcNow); });

        await undo.UndoAsync();

        stats.Received().InvalidateCache();
    }
}
