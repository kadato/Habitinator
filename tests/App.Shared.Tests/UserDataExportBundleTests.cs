using System.IO.Compression;
using System.Text;
using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using FluentAssertions;

namespace App.Shared.Tests;

public sealed class UserDataExportBundleTests
{
    [Fact]
    public void Build_WritesTheJsonBackupCsvTablesAndReadme()
    {
        var data = SampleExport();

        var bytes = UserDataExportBundle.Build(data);

        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var names = archive.Entries.Select(entry => entry.FullName).ToList();
        names.Should().Equal(
            UserDataExportBundle.JsonEntryName,
            UserDataExportBundle.BoardEntryName,
            UserDataExportBundle.ChecklistEntryName,
            UserDataExportBundle.ActivityEntryName,
            UserDataExportBundle.ReadmeEntryName);

        var board = ReadEntry(archive, UserDataExportBundle.BoardEntryName);
        board.Should().StartWith("Section,Id,Title,Notes,Tags,Priority");
        board.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Should().HaveCount(4);

        var checklist = ReadEntry(archive, UserDataExportBundle.ChecklistEntryName);
        checklist.Should().Contain("Milk");
        checklist.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Should().HaveCount(2);

        var activity = ReadEntry(archive, UserDataExportBundle.ActivityEntryName);
        activity.Should().Contain("HabitPlus");
        activity.Should().Contain("DailyComplete");
        activity.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Should().HaveCount(3);

        var json = ReadEntry(archive, UserDataExportBundle.JsonEntryName);
        json.Should().Contain("\"Items\"");
        using var document = JsonDocument.Parse(json);
        document.RootElement.GetProperty("Items").GetArrayLength().Should().Be(3);

        var readme = ReadEntry(archive, UserDataExportBundle.ReadmeEntryName);
        readme.Should().Contain("Format version:");
        readme.Should().Contain(UserDataExportBundle.BoardEntryName);
    }

    [Fact]
    public void Build_EscapesCommasQuotesAndNewlines()
    {
        var data = SampleExport() with
        {
            Items =
            [
                new BoardSyncItem(BoardSection.Todo, new TodoItem
                {
                    Id = Guid.NewGuid(),
                    Title = "She said \"hi\", then left\nsecond line",
                    Notes = "a,b"
                })
            ]
        };

        using var archive = new ZipArchive(
            new MemoryStream(UserDataExportBundle.Build(data)),
            ZipArchiveMode.Read);
        var board = ReadEntry(archive, UserDataExportBundle.BoardEntryName);

        board.Should().Contain("\"She said \"\"hi\"\", then left\nsecond line\"");
        board.Should().Contain("\"a,b\"");
    }

    [Fact]
    public void Build_IncludesAiChatHistoryWhenTheCallerSuppliesIt()
    {
        var chatJson = """[{"Id":"thread-1","Title":"Plan the week","UpdatedAt":"2026-12-06T10:00:00Z","Entries":[]}]""";

        var bytes = UserDataExportBundle.Build(SampleExport(), chatJson);

        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var chat = ReadEntry(archive, UserDataExportBundle.AiChatEntryName);
        chat.Should().Be(chatJson);
        var readme = ReadEntry(archive, UserDataExportBundle.ReadmeEntryName);
        readme.Should().Contain(UserDataExportBundle.AiChatEntryName);
    }

    [Fact]
    public void Build_IncludesTheConflictJournalWhenTheCallerSuppliesIt()
    {
        var conflictsJson = """[{"ItemId":"6c1b4f38-6c1e-4e3a-9f5e-2b7c8d9e0f1a","Title":"Run"}]""";

        var bytes = UserDataExportBundle.Build(SampleExport(), aiChatJson: null, conflictsJson: conflictsJson);

        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        ReadEntry(archive, UserDataExportBundle.ConflictsEntryName).Should().Be(conflictsJson);
        ReadEntry(archive, UserDataExportBundle.ReadmeEntryName).Should().Contain(UserDataExportBundle.ConflictsEntryName);
    }

    private static UserDataExportDto SampleExport()
    {
        var today = new DateOnly(2026, 12, 6);
        var habit = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Read",
            Counter = 3,
            TargetCount = 5,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
        var daily = new DailyItem
        {
            Id = Guid.NewGuid(),
            Title = "Walk",
            ChecklistJson = DailyChecklistJson.Serialize([
                new DailyChecklistItem(Guid.NewGuid(), "Milk", true, today)
            ]),
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
        var todo = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "File taxes",
            TodoDueDate = today,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        return new UserDataExportDto(
            DateTimeOffset.UtcNow,
            [
                new BoardSyncItem(BoardSection.Habit, habit),
                new BoardSyncItem(BoardSection.Daily, daily),
                new BoardSyncItem(BoardSection.Todo, todo)
            ],
            [
                new UserActivityEventRecord(DateTimeOffset.UtcNow, ActivityEventType.HabitPlus, habit.Id, null, "Read"),
                new UserActivityEventRecord(DateTimeOffset.UtcNow, ActivityEventType.DailyComplete, daily.Id, null, "Walk")
            ],
            ExportedForLocalDay: today,
            FormatVersion: BoardProtocolVersion.Current);
    }

    private static string ReadEntry(ZipArchive archive, string name)
    {
        var entry = archive.GetEntry(name) ?? throw new InvalidOperationException($"Missing {name}.");
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
