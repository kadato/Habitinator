using System.Diagnostics;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Data;
using App.Web.Services;

using FluentAssertions;

using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace App.Web.IntegrationTests;

/// <summary>Load-shaped checks for the board, sync, statistics, and tag read paths.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class LargeBoardLoadTests(PostgresWebAppFactory factory)
{
    private const int TodoCount = 2_000;
    private const int DailyCount = 100;
    private const int HabitCount = 100;
    private const int ArchivedCount = 300;
    private const int EventCount = 5_000;
    private const int TagCount = 100;

    [Fact]
    public async Task A_two_thousand_item_board_serves_snapshot_sync_stats_and_tags()
    {
        var userId = await CreateUserAsync();
        await SeedAsync(userId);
        using var scope = factory.Services.CreateScope();
        var board = scope.ServiceProvider.GetRequiredService<BoardPersistenceService>();
        var sync = scope.ServiceProvider.GetRequiredService<BoardSyncDeltaService>();
        var stats = scope.ServiceProvider.GetRequiredService<ActivityStatisticsService>();

        var snapshotWatch = Stopwatch.StartNew();
        var snapshot = await board.GetSnapshotAsync(userId);
        snapshotWatch.Stop();

        snapshot.Truncated.Should().BeFalse();
        snapshot.Habits.Should().HaveCount(HabitCount);
        snapshot.Dailies.Should().HaveCount(DailyCount);
        snapshot.Todos.Should().HaveCount(TodoCount);
        snapshotWatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(15), "a 2,200-row snapshot must not take seconds on a healthy database");

        var paged = await board.GetSnapshotAsync(userId, limit: 100);
        (paged.Habits.Count + paged.Dailies.Count + paged.Todos.Count).Should().Be(100);

        var similarWatch = Stopwatch.StartNew();
        var similar = await board.FindSimilarActiveTitlesAsync(userId, BoardSection.Todo, "Todo 1999");
        similarWatch.Stop();

        similar.Should().Contain(match => match.Title == "Todo 1999", "paging still covers the last title on the board");
        similarWatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5), "a duplicate check must page without loading every title at once");

        var syncWatch = Stopwatch.StartNew();
        var cursor = DateTimeOffset.UtcNow.AddDays(-1).ToString("O");
        var seen = 0;
        var pages = 0;
        do
        {
            var delta = await sync.GetSyncDeltaAsync(userId, cursor, limitRaw: 1000);
            seen += delta.Items.Count;
            cursor = delta.NextCursor;
            pages++;
            pages.Should().BeLessThan(10, "paging must terminate");
        }
        while (cursor.Contains('|'));
        syncWatch.Stop();

        seen.Should().Be(TodoCount + DailyCount + HabitCount + ArchivedCount, "the delta includes active and archived rows");
        pages.Should().Be(3, "2,500 rows page as 1,000, 1,000, and 500");
        syncWatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(15));

        var statsWatch = Stopwatch.StartNew();
        var overview = await stats.GetOverviewAsync(userId, DailyGraphPeriods.Rolling370Days, tag: null);
        statsWatch.Stop();

        overview.Dashboard.TotalEvents.Should().Be(EventCount);
        overview.DailyContributions.Graphs.Should().HaveCount(DailyCount);
        overview.HabitContributions.Graphs.Should().HaveCount(HabitCount);
        statsWatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30), "the first overview call warms the calculator and EF model");

        var cache = scope.ServiceProvider.GetRequiredService<ActivityStatisticsCache>();
        cache.Invalidate(userId);
        var warmWatch = Stopwatch.StartNew();
        var warmOverview = await stats.GetOverviewAsync(userId, DailyGraphPeriods.Rolling370Days, tag: null);
        warmWatch.Stop();

        warmOverview.Dashboard.TotalEvents.Should().Be(EventCount);
        warmWatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5), "a warm overview call must stay fast on 5,000 events");

        var tagsWatch = Stopwatch.StartNew();
        var tags = await board.GetDistinctTagsAsync(userId);
        tagsWatch.Stop();

        tags.Should().HaveCount(TagCount);
        tagsWatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    private async Task<Guid> CreateUserAsync()
    {
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var suffix = Guid.NewGuid().ToString("N");
        var user = new ApplicationUser
        {
            UserName = $"load-{suffix}@integration.test",
            Email = $"load-{suffix}@integration.test",
            EmailConfirmed = true
        };
        var result = await userManager.CreateAsync(user, "TestUser1!Aa");
        result.Succeeded.Should().BeTrue();
        return user.Id;
    }

    private async Task SeedAsync(Guid userId)
    {
        var todoIds = new List<Guid>(TodoCount);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var now = DateTimeOffset.UtcNow;
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var pending = new List<BoardItemEntity>(500);

        async Task FlushAsync()
        {
            db.BoardItems.AddRange(pending);
            await db.SaveChangesAsync();
            pending.Clear();
            db.ChangeTracker.Clear();
        }

        for (var i = 0; i < TodoCount; i++)
        {
            var id = Guid.NewGuid();
            todoIds.Add(id);
            pending.Add(new BoardItemEntity
            {
                Id = id,
                UserId = userId,
                Section = BoardSection.Todo,
                Title = $"Todo {i}",
                Tags = $"tag-{i % TagCount}",
                CreatedAtUtc = now.AddMilliseconds(i),
                UpdatedAtUtc = now.AddMilliseconds(i),
                SortOrder = i
            });
            if (pending.Count == 500)
            {
                await FlushAsync();
            }
        }

        for (var i = 0; i < DailyCount; i++)
        {
            pending.Add(new BoardItemEntity
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Section = BoardSection.Daily,
                Title = $"Daily {i}",
                Tags = $"tag-{i % TagCount}",
                DailyStartDate = new DateTime(today.Year, today.Month, today.Day, 0, 0, 0, DateTimeKind.Utc),
                DailyRepeatType = (int)DailyRepeatType.Daily,
                DailyRepeatInterval = 1,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            });
            if (pending.Count == 500)
            {
                await FlushAsync();
            }
        }

        for (var i = 0; i < HabitCount; i++)
        {
            pending.Add(new BoardItemEntity
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Section = BoardSection.Habit,
                Title = $"Habit {i}",
                Tags = $"tag-{i % TagCount}",
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            });
            if (pending.Count == 500)
            {
                await FlushAsync();
            }
        }

        for (var i = 0; i < ArchivedCount; i++)
        {
            pending.Add(new BoardItemEntity
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Section = BoardSection.Todo,
                Title = $"Archived {i}",
                Tags = "archived",
                IsArchived = true,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            });
            if (pending.Count == 500)
            {
                await FlushAsync();
            }
        }

        if (pending.Count > 0)
        {
            await FlushAsync();
        }

        var events = new List<UserActivityEventEntity>(500);
        for (var i = 0; i < EventCount; i++)
        {
            events.Add(new UserActivityEventEntity
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                OccurredAtUtc = now.AddDays(-(i % 360)).AddMinutes(-(i % 600)),
                EventType = ActivityEventType.TodoComplete,
                BoardItemId = todoIds[i % todoIds.Count]
            });
            if (events.Count == 500)
            {
                db.UserActivityEvents.AddRange(events);
                await db.SaveChangesAsync();
                events.Clear();
                db.ChangeTracker.Clear();
            }
        }

        if (events.Count > 0)
        {
            db.UserActivityEvents.AddRange(events);
            await db.SaveChangesAsync();
        }
    }
}
