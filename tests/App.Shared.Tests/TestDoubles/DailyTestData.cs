using App.Shared.RCL.Models;

namespace App.Shared.Tests.TestDoubles;

internal static class DailyTestData
{
    public static DateTimeOffset Utc(DateOnly day) =>
        new(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    public static DailyItem NewDaily(string title, DateTimeOffset createdUtc, DateOnly? start = null) => new()
    {
        Id = Guid.NewGuid(),
        Title = title,
        IsCompleted = false,
        Counter = 0,
        DailyStartDate = start,
        DailyRepeat = DailyRepeatType.Daily,
        DailyRepeatInterval = 1,
        CreatedAtUtc = createdUtc
    };
}
