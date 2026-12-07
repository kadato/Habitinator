using System.Text.Json;
using System.Text.RegularExpressions;

using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>Habit weekday schedules survive the dialog, the API, a reload, and the Due now filter.</summary>
public sealed partial class HabitScheduleE2ETests
{
    private const string HabitTitle = "Drink a glass of water";

    [GeneratedRegex("^Not due today\\. ")]
    private static partial Regex NotDueTodayRegex();

    [SkippableFact]
    public async Task Habit_weekdays_save_reload_and_filter_due_now()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        var titleButton = page.Locator("button.board-card__title", new() { HasTextString = HabitTitle }).First;
        await Assertions.Expect(titleButton)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 45_000 });
        await titleButton.ClickAsync(new LocatorClickOptions { Timeout = 15_000 });

        var dialog = page.Locator("[data-dialog-label='Edit habit']");
        await Assertions.Expect(dialog)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 15_000 });

        // Every day starts selected. Clear today so the habit is not due on any run day.
        var today = DateTime.Today.DayOfWeek;
        var expectedMask = 127 & ~(1 << (int)today);
        await dialog.GetByRole(AriaRole.Button, new() { Name = today.ToString(), Exact = true })
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });

        await WaitForHabitWeekdaysAsync(page, HabitTitle, expectedMask);
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(dialog)
            .ToBeHiddenAsync(new LocatorAssertionsToBeHiddenOptions { Timeout = 10_000 });

        var card = page.Locator(".board-card", new() { HasTextString = HabitTitle }).First;
        var badge = card.Locator(".board-habit-schedule");
        await Assertions.Expect(badge).ToHaveAttributeAsync(
            "title", NotDueTodayRegex());

        await page.GetByRole(AriaRole.Button, new() { Name = "Due now", Exact = true })
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });
        await Assertions.Expect(page.Locator("button.board-card__title", new() { HasTextString = HabitTitle }))
            .ToHaveCountAsync(0);

        await page.GetByRole(AriaRole.Button, new() { Name = "All", Exact = true })
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });
        await Assertions.Expect(page.Locator("button.board-card__title", new() { HasTextString = HabitTitle }))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });

        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await Assertions.Expect(page.Locator(".board-card", new() { HasTextString = HabitTitle }).First
                .Locator(".board-habit-schedule"))
            .ToHaveAttributeAsync("title",
                NotDueTodayRegex(),
                new LocatorAssertionsToHaveAttributeOptions { Timeout = 45_000 });
    }

    private static async Task WaitForHabitWeekdaysAsync(IPage page, string title, int expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (DateTime.UtcNow < deadline)
        {
            var response = await page.Context.APIRequest.GetAsync($"{WebE2E.BaseUrl}/api/board");
            response.Ok.Should().BeTrue();
            using var document = JsonDocument.Parse(await response.BodyAsync());
            foreach (var habit in document.RootElement.GetProperty("habits").EnumerateArray())
            {
                if (habit.GetProperty("title").GetString() == title
                    && habit.TryGetProperty("habitWeekdays", out var weekdays)
                    && weekdays.GetInt32() == expected)
                {
                    return;
                }
            }

            await Task.Delay(500);
        }

        throw new InvalidOperationException($"Habit '{title}' did not reach weekday mask {expected}.");
    }
}
