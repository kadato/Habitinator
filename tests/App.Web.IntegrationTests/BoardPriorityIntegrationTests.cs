using System.Net.Http.Headers;
using System.Net.Http.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using FluentAssertions;

using Microsoft.AspNetCore.Mvc.Testing;

namespace App.Web.IntegrationTests;

/// <summary>
///     The priority field travels through the REST update path for every section and comes back
///     on the snapshot. Stored values outside the enum normalize to None instead of throwing.
/// </summary>
[Collection(nameof(IntegrationCollection))]
public sealed class BoardPriorityIntegrationTests(PostgresWebAppFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = JsonDefaults.Api;

    [Fact]
    public async Task UpdateHabit_PersistsPriority_InSnapshot()
    {
        var (client, habit) = await CreateAsync(BoardSection.Habit, "Read");

        using var put = new HttpRequestMessage(HttpMethod.Put, $"/api/board/habits/{habit.Id}");
        put.Content = JsonContent.Create(new HabitUpdateRequest(
            "Read", null, null, true, true, HabitResetPeriod.Daily, 0, 0,
            Priority: BoardPriority.High), options: Json);
        var update = await client.SendAsync(put);
        update.EnsureSuccessStatusCode();

        var updated = await update.Content.ReadFromJsonAsync<HabitItem>(Json);
        updated!.Priority.Should().Be(BoardPriority.High);

        var snapshot = await client.GetFromJsonAsync<BoardSnapshot>("/api/board", Json);
        snapshot!.Habits.Single(h => h.Id == habit.Id).Priority.Should().Be(BoardPriority.High);
    }

    [Fact]
    public async Task UpdateDaily_PersistsPriority_InSnapshot()
    {
        var (client, daily) = await CreateAsync(BoardSection.Daily, "Stretch");

        using var put = new HttpRequestMessage(HttpMethod.Put, $"/api/board/dailies/{daily.Id}");
        put.Content = JsonContent.Create(new DailyUpdateRequest(
            "Stretch", null, null, null, DailyRepeatType.Daily, 1, null,
            Priority: BoardPriority.Medium), options: Json);
        var update = await client.SendAsync(put);
        update.EnsureSuccessStatusCode();

        var updated = await update.Content.ReadFromJsonAsync<DailyItem>(Json);
        updated!.Priority.Should().Be(BoardPriority.Medium);

        var snapshot = await client.GetFromJsonAsync<BoardSnapshot>("/api/board", Json);
        snapshot!.Dailies.Single(d => d.Id == daily.Id).Priority.Should().Be(BoardPriority.Medium);
    }

    [Fact]
    public async Task UpdateTodo_PersistsPriority_InSnapshot()
    {
        var (client, todo) = await CreateAsync(BoardSection.Todo, "File taxes");

        using var put = new HttpRequestMessage(HttpMethod.Put, $"/api/board/todos/{todo.Id}");
        put.Content = JsonContent.Create(new TodoUpdateRequest(
            "File taxes", null, null, null, null,
            Priority: BoardPriority.Urgent), options: Json);
        var update = await client.SendAsync(put);
        update.EnsureSuccessStatusCode();

        var updated = await update.Content.ReadFromJsonAsync<TodoItem>(Json);
        updated!.Priority.Should().Be(BoardPriority.Urgent);

        var snapshot = await client.GetFromJsonAsync<BoardSnapshot>("/api/board", Json);
        snapshot!.Todos.Single(t => t.Id == todo.Id).Priority.Should().Be(BoardPriority.Urgent);
    }

    [Fact]
    public async Task UpdateHabit_StoresAnUnknownPriorityAsNone()
    {
        var (client, habit) = await CreateAsync(BoardSection.Habit, "Read");

        using var put = new HttpRequestMessage(HttpMethod.Put, $"/api/board/habits/{habit.Id}");
        put.Content = JsonContent.Create(new HabitUpdateRequest(
            "Read", null, null, true, true, HabitResetPeriod.Daily, 0, 0,
            Priority: (BoardPriority)99), options: Json);
        var update = await client.SendAsync(put);
        update.EnsureSuccessStatusCode();

        var updated = await update.Content.ReadFromJsonAsync<HabitItem>(Json);
        updated!.Priority.Should().Be(BoardPriority.None);
    }

    private async Task<(HttpClient Client, BoardItem Item)> CreateAsync(BoardSection section, string title)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var token = await RegisterAndLoginAsync(client);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var create = await client.PostAsJsonAsync($"/api/board/{section}", new ItemTitleRequest(title), Json);
        create.EnsureSuccessStatusCode();
        var item = await create.Content.ReadFromJsonAsync<BoardItem>(Json)
                   ?? throw new InvalidOperationException("Empty board item response.");
        return (client, item);
    }

    private static async Task<string> RegisterAndLoginAsync(HttpClient client)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var email = $"priority-{suffix}@integration.test";
        const string password = "TestUser1!Aa";

        var reg = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(email, password));
        reg.EnsureSuccessStatusCode();

        var login = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(email, password, RememberMe: false));
        login.EnsureSuccessStatusCode();
        var payload = await login.Content.ReadFromJsonAsync<LoginResponse>(Json);
        return payload!.AccessToken;
    }
}
