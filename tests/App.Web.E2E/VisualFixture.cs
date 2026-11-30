using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>
///     A board and activity log with fixed dates. The demo clone is seeded relative to the
///     real clock, so its stats and upcoming surfaces change every day. Importing this
///     fixture and pinning the browser clock makes those surfaces comparable from run to run.
/// </summary>
internal static class VisualFixture
{
    /// <summary>The fixed "now" for pages that render relative dates.</summary>
    public static readonly DateTime AnchorInstant = new(2026, 11, 12, 9, 0, 0, DateTimeKind.Utc);

    public static async Task ImportAsync(IPage page)
    {
        var payload = JsonSerializer.Serialize(CreateExport(), JsonSerializerOptions.Web);
        var response = await page.Context.APIRequest.PostAsync(
            $"{WebE2E.BaseUrl}/api/account/import",
            new APIRequestContextOptions
            {
                Data = payload,
                Headers = new Dictionary<string, string> { ["Content-Type"] = "application/json" }
            });
        response.Ok.Should().BeTrue(
            $"the visual fixture must import: {response.Status} {await response.TextAsync()}");
    }

    /// <summary>Waits until the client mirror holds the imported board, not the demo board.</summary>
    public static async Task WaitForMirrorAsync(IPage page)
    {
        await page.WaitForFunctionAsync(
            """
            async () => {
              if (!globalThis.habBoardStore) return false;
              try {
                const state = JSON.parse(await globalThis.habBoardStore.load() || '{}');
                return Array.isArray(state.items) &&
                  state.items.some(item => item.title === 'Practice guitar') &&
                  state.items.some(item => item.title === 'Morning pages');
              } catch (err) {
                return false;
              }
            }
            """,
            null,
            new PageWaitForFunctionOptions { Timeout = 60_000 });
    }

    public static UserDataExportDto CreateExport()
    {
        // Items are globally unique rows, so a fixed id would collide with an earlier
        // clone's import. The ids never reach the screen; every visible value is fixed.
        var habitId = Guid.NewGuid();
        var morningPagesId = Guid.NewGuid();
        var eveningWalkId = Guid.NewGuid();
        var libraryBooksId = Guid.NewGuid();

        var items = new List<BoardSyncItem>
        {
            new(BoardSection.Habit, new HabitItem
            {
                Id = habitId,
                Title = "Practice guitar",
                Notes = "Fifteen minutes of scales.",
                Tags = "learning",
                TargetCount = 3,
                SortOrder = 1
            }),
            new(BoardSection.Daily, new DailyItem
            {
                Id = morningPagesId,
                Title = "Morning pages",
                Tags = "focus",
                DailyStartDate = new DateOnly(2025, 1, 6),
                SortOrder = 2
            }),
            new(BoardSection.Daily, new DailyItem
            {
                Id = eveningWalkId,
                Title = "Evening walk",
                Tags = "health",
                DailyStartDate = new DateOnly(2025, 1, 6),
                SortOrder = 3
            }),
            new(BoardSection.Todo, new TodoItem
            {
                Id = libraryBooksId,
                Title = "Return library books",
                Tags = "errands",
                TodoDueDate = new DateOnly(2026, 11, 9),
                SortOrder = 4
            }),
            new(BoardSection.Todo, new TodoItem
            {
                Id = Guid.NewGuid(),
                Title = "Book the venue",
                Tags = "work",
                TodoDueDate = new DateOnly(2026, 11, 12),
                SortOrder = 5
            }),
            new(BoardSection.Todo, new TodoItem
            {
                Id = Guid.NewGuid(),
                Title = "Send the recap",
                TodoDueDate = new DateOnly(2026, 11, 13),
                SortOrder = 6
            }),
            new(BoardSection.Todo, new TodoItem
            {
                Id = Guid.NewGuid(),
                Title = "Renew the domain",
                IsCompleted = true,
                TodoDueDate = new DateOnly(2026, 11, 12),
                SortOrder = 7
            })
        };

        return new UserDataExportDto(
            new DateTimeOffset(2026, 1, 4, 12, 0, 0, TimeSpan.Zero),
            items,
            CreateEvents(habitId, morningPagesId, eveningWalkId, libraryBooksId),
            ExportedForLocalDay: new DateOnly(2026, 1, 4));
    }

    /// <summary>
    ///     Fixed 2025 activity. The year is complete, so selecting the 2025 period never
    ///     sees the clock advance and the heatmap never rolls.
    /// </summary>
    private static List<UserActivityEventRecord> CreateEvents(
        Guid habitId,
        Guid morningPagesId,
        Guid eveningWalkId,
        Guid libraryBooksId)
    {
        var events = new List<UserActivityEventRecord>();
        var start = new DateOnly(2025, 1, 6);
        var end = new DateOnly(2025, 12, 21);

        for (var day = start; day <= end; day = day.AddDays(1))
        {
            var offset = day.DayNumber - start.DayNumber;
            var weekday = day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);

            if (offset % 2 == 0)
            {
                events.Add(Event(day, 7, 30, ActivityEventType.DailyComplete, morningPagesId, "Morning pages"));
            }

            if (weekday && offset % 3 == 0)
            {
                events.Add(Event(day, 8, 15, ActivityEventType.HabitPlus, habitId, "Practice guitar"));
            }

            if (offset % 7 == 0)
            {
                events.Add(Event(day, 18, 0, ActivityEventType.DailyComplete, eveningWalkId, "Evening walk"));
            }

            if (day.DayOfWeek == DayOfWeek.Wednesday)
            {
                events.Add(Event(day, 10, 0, ActivityEventType.TimerSession, habitId, "Practice guitar", 1500));
            }

            if (offset % 11 == 0)
            {
                events.Add(Event(day, 16, 45, ActivityEventType.TodoComplete, libraryBooksId, "Return library books"));
            }
        }

        return events;
    }

    private static UserActivityEventRecord Event(
        DateOnly day,
        int hour,
        int minute,
        ActivityEventType type,
        Guid boardItemId,
        string label,
        int? durationSeconds = null) =>
        new(
            new DateTimeOffset(day.ToDateTime(new TimeOnly(hour, minute)), TimeSpan.Zero),
            type,
            boardItemId,
            durationSeconds,
            label);
}
