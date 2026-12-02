using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

using App.Shared.RCL.Models;

using FluentAssertions;

using Microsoft.AspNetCore.Mvc.Testing;

namespace App.Web.IntegrationTests;

[Collection(nameof(IntegrationCollection))]
public sealed class MoveItemIntegrationTests(PostgresWebAppFactory factory)
{
    private static readonly JsonSerializerOptions s_json = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public async Task Move_todo_to_daily_keeps_common_fields_and_resets_the_rest()
    {
        var (client, token) = await CreateClientAsync();
        var created = await CreateItemAsync(client, token, BoardSection.Todo, "Pay rent");
        await UpdateTodoAsync(client, token, created.Id, new DateOnly(2027, 1, 31), TodoRepeatType.Monthly);

        var moved = await MoveAsync(client, token, BoardSection.Todo, created.Id, BoardSection.Daily);

        moved.Id.Should().Be(created.Id);
        moved.Section.Should().Be(BoardSection.Daily);
        moved.Title.Should().Be("Pay rent");
        var daily = moved.Should().BeOfType<DailyItem>().Subject;
        daily.IsCompleted.Should().BeFalse();
        daily.DailyStartDate.Should().BeNull();
        daily.DailyRepeat.Should().Be(DailyRepeatType.Daily);
        daily.DailyRepeatInterval.Should().Be(1);

        var read = await GetItemAsync(client, token, created.Id);
        read.Should().BeOfType<DailyItem>().Subject.DailyRepeat.Should().Be(DailyRepeatType.Daily);

        var snapshot = await GetSnapshotAsync(client, token);
        snapshot.Todos.Should().BeEmpty();
        snapshot.Dailies.Should().ContainSingle(x => x.Id == created.Id);
    }

    [Fact]
    public async Task Move_habit_to_todo_clears_counters_and_completion()
    {
        var (client, token) = await CreateClientAsync();
        var created = await CreateItemAsync(client, token, BoardSection.Habit, "Read");
        await IncrementHabitAsync(client, token, created.Id);

        var moved = await MoveAsync(client, token, BoardSection.Habit, created.Id, BoardSection.Todo);

        var todo = moved.Should().BeOfType<TodoItem>().Subject;
        todo.Section.Should().Be(BoardSection.Todo);
        todo.Title.Should().Be("Read");
        todo.IsCompleted.Should().BeFalse();
        todo.TodoDueDate.Should().BeNull();
        todo.TodoRepeat.Should().Be(TodoRepeatType.None);

        var snapshot = await GetSnapshotAsync(client, token);
        snapshot.Habits.Should().BeEmpty();
        snapshot.Todos.Should().ContainSingle(x => x.Id == created.Id);
    }

    [Fact]
    public async Task Move_to_the_same_section_keeps_the_item_state()
    {
        var (client, token) = await CreateClientAsync();
        var created = await CreateItemAsync(client, token, BoardSection.Todo, "Water plants");
        var completed = await ToggleAsync(client, token, BoardSection.Todo, created.Id);
        completed.Should().BeOfType<TodoItem>().Subject.IsCompleted.Should().BeTrue();

        var moved = await MoveAsync(client, token, BoardSection.Todo, created.Id, BoardSection.Todo);

        moved.Should().BeOfType<TodoItem>().Subject.IsCompleted.Should().BeTrue();
    }

    [Fact]
    public async Task Move_of_a_missing_item_returns_not_found()
    {
        var (client, token) = await CreateClientAsync();

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/board/Todo/{Guid.NewGuid()}/move");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = JsonContent.Create(new MoveItemRequest(BoardSection.Daily));
        var res = await client.SendAsync(request);

        res.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private async Task<(HttpClient Client, string Token)> CreateClientAsync()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var token = await RegisterAndLoginAsync(client);
        return (client, token);
    }

    private static async Task<BoardItem> CreateItemAsync(HttpClient client, string token, BoardSection section, string title)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/board/{section}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = JsonContent.Create(new ItemTitleRequest(title));
        var res = await client.SendAsync(request);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<BoardItem>(s_json))!;
    }

    private static async Task UpdateTodoAsync(HttpClient client, string token, Guid itemId, DateOnly dueDate, TodoRepeatType repeat)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/board/todos/{itemId}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = JsonContent.Create(new TodoUpdateRequest(
            "Pay rent", null, null, null, dueDate, Repeat: repeat));
        var res = await client.SendAsync(request);
        res.EnsureSuccessStatusCode();
    }

    private static async Task<BoardItem> IncrementHabitAsync(HttpClient client, string token, Guid itemId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/board/habits/{itemId}/increment");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var res = await client.SendAsync(request);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<BoardItem>(s_json))!;
    }

    private static async Task<BoardItem> ToggleAsync(HttpClient client, string token, BoardSection section, Guid itemId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/board/{section}/{itemId}/toggle");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var res = await client.SendAsync(request);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<BoardItem>(s_json))!;
    }

    private static async Task<BoardItem> MoveAsync(
        HttpClient client,
        string token,
        BoardSection section,
        Guid itemId,
        BoardSection targetSection)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/board/{section}/{itemId}/move");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = JsonContent.Create(new MoveItemRequest(targetSection));
        var res = await client.SendAsync(request);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<BoardItem>(s_json))!;
    }

    private static async Task<BoardItem> GetItemAsync(HttpClient client, string token, Guid itemId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/board/items/{itemId}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var res = await client.SendAsync(request);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<BoardItem>(s_json))!;
    }

    private static async Task<BoardSnapshot> GetSnapshotAsync(HttpClient client, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/board");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var res = await client.SendAsync(request);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<BoardSnapshot>(s_json))!;
    }

    private static async Task<string> RegisterAndLoginAsync(HttpClient client)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var email = $"move-{suffix}@integration.test";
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
