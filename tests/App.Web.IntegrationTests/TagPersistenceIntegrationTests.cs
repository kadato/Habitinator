using App.Shared.RCL.Models;
using App.Web.Data;
using App.Web.Services;

using FluentAssertions;

using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace App.Web.IntegrationTests;

[Collection(nameof(IntegrationCollection))]
public sealed class TagPersistenceIntegrationTests(PostgresWebAppFactory factory)
{
    [Fact]
    public async Task Distinct_tags_ignore_archived_deleted_rows_and_dedupe_casing()
    {
        var userId = await CreateUserAsync();
        await SeedAsync(userId,
            ("One", "Work", false, false),
            ("Two", "work, Home", false, false),
            ("Three", "home", false, false),
            ("Archived", "ArchivedTag", true, false),
            ("Deleted", "DeletedTag", false, true),
            ("Untagged", null, false, false));

        var tags = await WithBoardAsync(service => service.GetDistinctTagsAsync(userId));

        tags.Select(tag => tag.ToLowerInvariant()).Should().Equal("home", "work");
    }

    [Fact]
    public async Task Rename_rewrites_whole_tags_only_and_includes_archived_rows()
    {
        var userId = await CreateUserAsync();
        var rows = new List<(string Title, string? Tags, bool Archived, bool Deleted)>();
        for (var i = 0; i < 600; i++)
        {
            rows.Add(($"Work {i}", "work", false, false));
        }
        for (var i = 0; i < 600; i++)
        {
            rows.Add(($"Homework {i}", "homework", false, false));
        }
        rows.Add(("Both", "work, office", false, false));
        rows.Add(("Mixed", "WORK, play", false, false));
        rows.Add(("Archived", "work", true, false));
        rows.Add(("Deleted", "work", false, true));
        var ids = await SeedAsync(userId, rows.ToArray());

        var updated = await WithBoardAsync(service => service.RenameTagAsync(userId, "work", "office"));

        updated.Should().Be(603, "600 live rows plus the mixed row, the casing row, and the archived row");
        (await ReadTagsAsync(ids[0])).Should().Be("office");
        (await ReadTagsAsync(ids[600])).Should().Be("homework", "a whole tag match must not rewrite homework");
        (await ReadTagsAsync(ids[1200])).Should().Be("office", "duplicates are removed after the replace");
        (await ReadTagsAsync(ids[1201])).Should().Be("office,play");
        (await ReadTagsAsync(ids[1202])).Should().Be("office", "archived rows are rewritten too");
        (await ReadTagsAsync(ids[1203])).Should().Be("work", "deleted rows are tombstones and stay untouched");
    }

    [Fact]
    public async Task Delete_removes_whole_tags_and_clears_empty_lists()
    {
        var userId = await CreateUserAsync();
        var ids = await SeedAsync(userId,
            ("Only", "work", false, false),
            ("Pair", "work, home", false, false),
            ("Substring", "homework", false, false),
            ("Archived", "work", true, false),
            ("Deleted", "work", false, true));

        var updated = await WithBoardAsync(service => service.DeleteTagAsync(userId, "work"));

        updated.Should().Be(3, "the two live rows and the archived row change");
        (await ReadTagsAsync(ids[0])).Should().BeNull();
        (await ReadTagsAsync(ids[1])).Should().Be("home");
        (await ReadTagsAsync(ids[2])).Should().Be("homework");
        (await ReadTagsAsync(ids[3])).Should().BeNull();
        (await ReadTagsAsync(ids[4])).Should().Be("work");
    }

    [Fact]
    public async Task Rename_and_delete_leave_other_users_alone()
    {
        var owner = await CreateUserAsync();
        var other = await CreateUserAsync();
        var ownerIds = await SeedAsync(owner, ("Owner", "work", false, false));
        var otherIds = await SeedAsync(other, ("Other", "work", false, false));

        await WithBoardAsync(service => service.RenameTagAsync(owner, "work", "office"));
        await WithBoardAsync(service => service.DeleteTagAsync(owner, "office"));

        (await ReadTagsAsync(ownerIds[0])).Should().BeNull();
        (await ReadTagsAsync(otherIds[0])).Should().Be("work");
    }

    private async Task<Guid> CreateUserAsync()
    {
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var suffix = Guid.NewGuid().ToString("N");
        var user = new ApplicationUser
        {
            UserName = $"tags-{suffix}@integration.test",
            Email = $"tags-{suffix}@integration.test",
            EmailConfirmed = true
        };
        var result = await userManager.CreateAsync(user, "TestUser1!Aa");
        result.Succeeded.Should().BeTrue();
        return user.Id;
    }

    private async Task<List<Guid>> SeedAsync(
        Guid userId,
        params (string Title, string? Tags, bool Archived, bool Deleted)[] rows)
    {
        var ids = new List<Guid>(rows.Length);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var now = DateTimeOffset.UtcNow;
        var index = 0;
        foreach (var batch in rows.Chunk(500))
        {
            foreach (var row in batch)
            {
                var id = Guid.NewGuid();
                ids.Add(id);
                db.BoardItems.Add(new BoardItemEntity
                {
                    Id = id,
                    UserId = userId,
                    Section = BoardSection.Todo,
                    Title = row.Title,
                    Tags = row.Tags,
                    IsArchived = row.Archived,
                    DeletedAtUtc = row.Deleted ? now : null,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now,
                    SortOrder = index++
                });
            }

            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }

        return ids;
    }

    private async Task<string?> ReadTagsAsync(Guid itemId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.BoardItems.AsNoTracking()
            .Where(item => item.Id == itemId)
            .Select(item => item.Tags)
            .SingleAsync();
    }

    private async Task<T> WithBoardAsync<T>(Func<BoardPersistenceService, Task<T>> action)
    {
        using var scope = factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<BoardPersistenceService>();
        return await action(service);
    }
}
