using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

using App.Shared.RCL.Models;
using App.Web.Data;

using FluentAssertions;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace App.Web.IntegrationTests;

[Collection(nameof(IntegrationCollection))]
public sealed class TodoRepeatIntegrationTests(PostgresWebAppFactory factory)
{
    private static readonly JsonSerializerOptions s_json = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public async Task UpdateTodo_StoresTheRepeatRule()
    {
        var (client, token) = await CreateClientAsync();
        var created = await CreateTodoAsync(client, token, "Pay rent");
        var due = new DateOnly(2027, 1, 31);
        var end = new DateOnly(2027, 12, 31);

        var updated = await UpdateTodoAsync(client, token, created.Id, due, TodoRepeatType.Monthly, 2, end, 31);

        updated.TodoDueDate.Should().Be(due);
        updated.TodoRepeat.Should().Be(TodoRepeatType.Monthly);
        updated.TodoRepeatInterval.Should().Be(2);
        updated.TodoRepeatAnchorDay.Should().Be(31);
        updated.TodoRepeatEndDate.Should().Be(end);

        var read = await GetItemAsync(client, token, created.Id);
        read.TodoRepeat.Should().Be(TodoRepeatType.Monthly);
        read.TodoRepeatInterval.Should().Be(2);
        read.TodoRepeatAnchorDay.Should().Be(31);
        read.TodoRepeatEndDate.Should().Be(end);
    }

    [Fact]
    public async Task Snapshot_KeepsTheMonthlyAnchorDayAcrossFebruary()
    {
        var (client, token) = await CreateClientAsync();
        var created = await CreateTodoAsync(client, token, "Pay rent");
        await UpdateTodoAsync(
            client,
            token,
            created.Id,
            new DateOnly(2026, 1, 31),
            TodoRepeatType.Monthly,
            1,
            null,
            31);

        // The row holds February's clamped occurrence. The next read must project March 31,
        // not March 28, because the anchor is still the 31st.
        using (var scope = factory.Services.CreateScope())
        {
            var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
            await using var db = await dbFactory.CreateDbContextAsync();
            var entity = await db.BoardItems.FirstAsync(x => x.Id == created.Id);
            var february = new DateOnly(2026, 2, 28).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            entity.DailyStartDate = february;
            entity.IsCompleted = true;
            entity.TodoLastCompletedOn = february;
            await db.SaveChangesAsync();
        }

        var reopened = await GetItemAsync(client, token, created.Id);

        reopened.IsCompleted.Should().BeFalse();
        reopened.TodoDueDate.Should().Be(new DateOnly(2026, 3, 31));
        reopened.TodoRepeatAnchorDay.Should().Be(31);
    }

    [Fact]
    public async Task ToggleTodo_SetsAndClearsTheCompletionDay()
    {
        var (client, token) = await CreateClientAsync();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var created = await CreateTodoAsync(client, token, "Water plants");
        await UpdateTodoAsync(client, token, created.Id, today, TodoRepeatType.Daily, 1, null);

        var completed = await ToggleAsync(client, token, created.Id);

        completed.IsCompleted.Should().BeTrue();
        completed.TodoLastCompletedOn.Should().Be(today);

        var reopened = await ToggleAsync(client, token, created.Id);

        reopened.IsCompleted.Should().BeFalse();
        reopened.TodoLastCompletedOn.Should().BeNull();
        reopened.TodoDueDate.Should().Be(today);
    }

    [Fact]
    public async Task ClearingTheDueDate_ClearsTheRepeatRule()
    {
        var (client, token) = await CreateClientAsync();
        var created = await CreateTodoAsync(client, token, "Pay rent");
        await UpdateTodoAsync(
            client,
            token,
            created.Id,
            new DateOnly(2027, 1, 31),
            TodoRepeatType.Monthly,
            1,
            new DateOnly(2027, 12, 31));

        var cleared = await UpdateTodoAsync(client, token, created.Id, null, TodoRepeatType.None, 1, null);

        cleared.TodoDueDate.Should().BeNull();
        cleared.TodoRepeat.Should().Be(TodoRepeatType.None);
        cleared.TodoRepeatEndDate.Should().BeNull();
    }

    [Fact]
    public async Task Snapshot_ReopensACompletedRepeatOnItsNextOccurrence()
    {
        var (client, token) = await CreateClientAsync();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var yesterday = today.AddDays(-1);
        var created = await CreateTodoAsync(client, token, "Water plants");
        await UpdateTodoAsync(client, token, created.Id, yesterday, TodoRepeatType.Daily, 1, null);
        await ToggleAsync(client, token, created.Id);

        // Move the stored completion back one day, the state the board holds when the
        // app was closed overnight. The server projection must show today's occurrence.
        using (var scope = factory.Services.CreateScope())
        {
            var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
            await using var db = await dbFactory.CreateDbContextAsync();
            var entity = await db.BoardItems.FirstAsync(x => x.Id == created.Id);
            var yesterdayUtc = yesterday.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            entity.DailyStartDate = yesterdayUtc;
            entity.TodoLastCompletedOn = yesterdayUtc;
            entity.IsCompleted = true;
            await db.SaveChangesAsync();
        }

        var reopened = await GetItemAsync(client, token, created.Id);

        reopened.IsCompleted.Should().BeFalse();
        reopened.TodoDueDate.Should().Be(today);
        reopened.TodoLastCompletedOn.Should().BeNull();
    }

    private async Task<(HttpClient Client, string Token)> CreateClientAsync()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var token = await RegisterAndLoginAsync(client);
        return (client, token);
    }

    private static async Task<TodoItem> UpdateTodoAsync(
        HttpClient client,
        string token,
        Guid itemId,
        DateOnly? dueDate,
        TodoRepeatType repeat,
        int repeatInterval,
        DateOnly? repeatEndDate,
        int? repeatAnchorDay = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/board/todos/{itemId}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = JsonContent.Create(new TodoUpdateRequest(
            "Pay rent",
            null,
            null,
            null,
            dueDate,
            Repeat: repeat,
            RepeatInterval: repeatInterval,
            RepeatEndDate: repeatEndDate,
            RepeatAnchorDay: repeatAnchorDay));
        var res = await client.SendAsync(request);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<TodoItem>(s_json))!;
    }

    private static async Task<TodoItem> ToggleAsync(HttpClient client, string token, Guid itemId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/board/Todo/{itemId}/toggle");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var res = await client.SendAsync(request);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<TodoItem>(s_json))!;
    }

    private static async Task<TodoItem> GetItemAsync(HttpClient client, string token, Guid itemId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/board/items/{itemId}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var res = await client.SendAsync(request);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<TodoItem>(s_json))!;
    }

    private static async Task<BoardItem> CreateTodoAsync(HttpClient client, string token, string title)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/board/Todo");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = JsonContent.Create(new ItemTitleRequest(title));
        var res = await client.SendAsync(request);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<BoardItem>(s_json))!;
    }

    private static async Task<string> RegisterAndLoginAsync(HttpClient client)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var email = $"todo-repeat-{suffix}@integration.test";
        const string password = "TestUser1!Aa";

        var register = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(email, password));
        register.EnsureSuccessStatusCode();
        var login = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(email, password, RememberMe: false));
        login.EnsureSuccessStatusCode();
        return (await login.Content.ReadFromJsonAsync<LoginResponse>(s_json))!.AccessToken;
    }
}
