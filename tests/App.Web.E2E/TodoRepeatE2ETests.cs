using System.Globalization;
using System.Text.Json;

using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>A recurring to-do saves through the editor, survives a reload, and completes into the Done tab.</summary>
public sealed class TodoRepeatE2ETests
{
    private const string TodoTitle = "Submit project draft";

    [SkippableFact]
    public async Task Todo_repeat_saves_reloads_and_completes()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await WebE2E.SignInAsGuestAsync(page);

        var titleButton = page.Locator("button.board-card__title", new() { HasTextString = TodoTitle }).First;
        await Assertions.Expect(titleButton)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 45_000 });
        await titleButton.ClickAsync(new LocatorClickOptions { Timeout = 15_000 });

        var dialog = page.Locator("[data-dialog-label='Edit todo']");
        await Assertions.Expect(dialog)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 15_000 });

        await dialog.Locator("[aria-label='Repeats']").ClickAsync(new LocatorClickOptions { Timeout = 10_000 });
        await page.Locator(".mud-popover-open .mud-list-item", new() { HasTextString = "Weekly" })
            .First.ClickAsync(new LocatorClickOptions { Timeout = 10_000 });
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Increase repeat interval", Exact = true })
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });

        await WaitForTodoRepeatAsync(page, TodoTitle);

        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(dialog)
            .ToBeHiddenAsync(new LocatorAssertionsToBeHiddenOptions { Timeout = 10_000 });

        var card = page.Locator(".board-card", new() { HasTextString = TodoTitle }).First;
        await Assertions.Expect(card.Locator(".board-todo-repeat"))
            .ToHaveAttributeAsync("title", "Repeats every 2 weeks.");

        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await Assertions.Expect(
                page.Locator(".board-card", new() { HasTextString = TodoTitle }).First.Locator(".board-todo-repeat"))
            .ToHaveAttributeAsync("title", "Repeats every 2 weeks.",
                new LocatorAssertionsToHaveAttributeOptions { Timeout = 45_000 });

        // The upcoming schedule forecasts the next occurrence, which is two weeks after the due date.
        var nextOccurrence = await NextOccurrenceAsync(page, TodoTitle);
        var nextOccurrenceKey = nextOccurrence.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        await page.GotoAsync(
            $"{WebE2E.BaseUrl}/upcoming?date={nextOccurrenceKey}",
            new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        var agenda = page.Locator($"#upcoming-day-{nextOccurrenceKey}");
        await Assertions.Expect(agenda.GetByRole(AriaRole.Button, new() { Name = TodoTitle, Exact = true }))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 45_000 });
        await Assertions.Expect(agenda).ToContainTextAsync("Repeats every 2 weeks");
        await Assertions.Expect(
                agenda.GetByRole(AriaRole.Button, new() { Name = $"Mark {TodoTitle} complete", Exact = true }))
            .ToHaveCountAsync(0);

        await page.GotoAsync($"{WebE2E.BaseUrl}/", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await WebE2E.WaitForBoardReadyAsync(page);
        await Assertions.Expect(page.Locator($"button[aria-label='Toggle complete for {TodoTitle}']:visible").First)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 45_000 });

        await page.Locator($"button[aria-label='Toggle complete for {TodoTitle}']:visible")
            .First.ClickAsync(new LocatorClickOptions { Timeout = 15_000 });

        await page.GetByRole(AriaRole.Button, new() { Name = "Done: completed to-dos", Exact = true })
            .ClickAsync(new LocatorClickOptions { Timeout = 10_000 });
        var doneCard = page.Locator(".board-card", new() { HasTextString = TodoTitle }).First;
        await Assertions.Expect(doneCard.Locator(".board-todo-repeat"))
            .ToHaveAttributeAsync("title", "Repeats every 2 weeks.",
                new LocatorAssertionsToHaveAttributeOptions { Timeout = 10_000 });
    }

    private static async Task<DateOnly> NextOccurrenceAsync(IPage page, string title)
    {
        var response = await page.Context.APIRequest.GetAsync($"{WebE2E.BaseUrl}/api/board");
        response.Ok.Should().BeTrue();
        using var document = JsonDocument.Parse(await response.BodyAsync());
        foreach (var todo in document.RootElement.GetProperty("todos").EnumerateArray())
        {
            if (todo.GetProperty("title").GetString() != title)
            {
                continue;
            }

            var due = todo.GetProperty("todoDueDate").GetString();
            due.Should().NotBeNullOrWhiteSpace();
            var dueDate = DateOnly.ParseExact(due, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            return dueDate.AddDays(14);
        }

        throw new InvalidOperationException($"To-do '{title}' was not found when computing its next occurrence.");
    }

    private static async Task WaitForTodoRepeatAsync(IPage page, string title)
    {
        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (DateTime.UtcNow < deadline)
        {
            var response = await page.Context.APIRequest.GetAsync($"{WebE2E.BaseUrl}/api/board");
            response.Ok.Should().BeTrue();
            var body = await response.BodyAsync();
            using var document = JsonDocument.Parse(body);
            foreach (var todo in document.RootElement.GetProperty("todos").EnumerateArray())
            {
                if (todo.GetProperty("title").GetString() != title)
                {
                    continue;
                }

                if (todo.TryGetProperty("todoRepeat", out var repeat)
                    && repeat.GetInt32() == (int)RepeatKind.Weekly
                    && todo.TryGetProperty("todoRepeatInterval", out var interval)
                    && interval.GetInt32() == 2)
                {
                    return;
                }
            }

            await Task.Delay(500);
        }

        throw new InvalidOperationException($"To-do '{title}' did not store the weekly every-2-weeks repeat rule.");
    }

    private enum RepeatKind
    {
        None,
        Daily,
        Weekly,
        Monthly,
        Yearly
    }
}
