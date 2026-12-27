using App.Shared.RCL;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Data;

using Microsoft.EntityFrameworkCore;

namespace App.Web.Services;

public sealed record DailyBackfillArgs(
    DateOnly? DailyStart,
    DailyRepeatType Repeat,
    int Interval,
    int Streak,
    int Weekdays = 0);

public sealed partial class BoardPersistenceService(
    ApplicationDbContext dbContext,
    IDbContextFactory<ApplicationDbContext> dbContextFactory,
    MemoryCacheStore<CachedBoardSnapshot> snapshotCache,
    MemoryCacheStore<CachedStreakMap> streakCache,
    BoardChangeNotifier boardChangeNotifier,
    IUserTimeZoneService timeZone,
    DailyStreakCalculationService streakCalculator)
{
    public async Task<DateOnly> TodayAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var (today, _) = await TodayAndDayStartAsync(userId, cancellationToken);
        return today;
    }

    public Task<(DateOnly Today, TimeSpan? DayStartLocalTime)> TodayAndDayStartAsync(
        Guid userId,
        CancellationToken cancellationToken = default) =>
        UserDayContext.LoadAsync(dbContext, userId, timeZone, cancellationToken);

    internal Task<(DateOnly Today, TimeSpan? DayStartLocalTime, string? TimeZoneOverrideId)> TodayAndDayStartFullAsync(
        Guid userId,
        CancellationToken cancellationToken = default) =>
        UserDayContext.LoadFullAsync(dbContext, userId, timeZone, cancellationToken);

    private static IQueryable<BoardItemEntity> LiveBoardItems(ApplicationDbContext db, Guid userId) =>
        db.BoardItems.Where(x => x.UserId == userId && x.DeletedAtUtc == null && !x.IsArchived);

    private static BoardMutationStatus MatchExpected(BoardItemEntity? entity, DateTimeOffset? expectedUpdatedAtUtc)
    {
        if (entity is null)
        {
            return BoardMutationStatus.NotFound;
        }

        if (expectedUpdatedAtUtc is null)
        {
            return BoardMutationStatus.Ok;
        }

        // Compare at the precision the database stores. A client can still hold a
        // timestamp produced before the microsecond truncation. That value is the
        // same row version, not a concurrent edit.
        return BoardTimestamps.TruncateToMicroseconds(entity.UpdatedAtUtc)
            .Equals(BoardTimestamps.TruncateToMicroseconds(expectedUpdatedAtUtc.Value))
            ? BoardMutationStatus.Ok
            : BoardMutationStatus.Conflict;
    }

    private Task<BoardItemEntity?> FindLiveItemAsync(
        Guid userId,
        BoardSection section,
        Guid itemId,
        CancellationToken cancellationToken) =>
        dbContext.BoardItems.FirstOrDefaultAsync(
            x => x.UserId == userId && x.Section == section && x.Id == itemId && x.DeletedAtUtc == null,
            cancellationToken);

    /// <summary>
    ///     Shared mutation pipeline: load, expected-version check, mutate, save, map to model,
    ///     and notify. The mutate delegate returns <c>false</c> to abort the mutation with
    ///     <see cref="BoardMutationStatus.NotFound" /> without saving. <paramref name="toModel" />
    ///     returning <c>null</c> produces an <see cref="BoardMutationStatus.Ok" /> result without a model.
    /// </summary>
    private async Task<BoardMutationResult> MutateItemAsync(
        Guid userId,
        BoardSection section,
        Guid itemId,
        DateTimeOffset? expectedUpdatedAtUtc,
        Func<BoardItemEntity, Task<bool>> mutate,
        Func<BoardItemEntity, Task<BoardItem>>? toModel,
        CancellationToken cancellationToken,
        bool forceInvalidateStats = false)
    {
        var (entity, conflict) = await LoadAndCheckAsync(userId, section, itemId, expectedUpdatedAtUtc, cancellationToken);
        if (entity is null || conflict is not null)
        {
            var outcome = conflict is not null ? "conflict" : "not_found";
            AppTelemetry.RecordMutation(section.ToString(), outcome);
            if (conflict is not null)
            {
                AppTelemetry.RecordConflict(section.ToString());
            }

            return conflict ?? new BoardMutationResult(BoardMutationStatus.NotFound, null);
        }

        var beforeStatsState = StatsRelevantState.From(entity);
        var previousUpdatedAtUtc = entity.UpdatedAtUtc;
        entity.UpdatedAtUtc = BoardTimestamps.UtcNow();
        if (!await mutate(entity))
        {
            entity.UpdatedAtUtc = previousUpdatedAtUtc;
            AppTelemetry.RecordMutation(section.ToString(), "not_found");
            return new BoardMutationResult(BoardMutationStatus.NotFound, null);
        }

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            DiscardPendingMutationChanges();
            AppTelemetry.RecordMutation(section.ToString(), "conflict");
            AppTelemetry.RecordConflict(section.ToString());
            return await BuildConflictFromDatabaseAsync(userId, section, itemId, cancellationToken);
        }

        var invalidateStats = forceInvalidateStats || beforeStatsState != StatsRelevantState.From(entity);
        var model = toModel is null ? null : await toModel(entity);
        await boardChangeNotifier.NotifyBoardChangedAsync(userId, invalidateStats, cancellationToken);
        AppTelemetry.RecordMutation(section.ToString(), "ok");
        return new BoardMutationResult(BoardMutationStatus.Ok, model);
    }

    private sealed record StatsRelevantState
    {
        public required string Title { get; init; }
        public required string? Tags { get; init; }
        public required BoardSection Section { get; init; }
        public required DateTime? DailyStartDate { get; init; }
        public required int DailyRepeatType { get; init; }
        public required int DailyRepeatInterval { get; init; }
        public required int DailyWeekdays { get; init; }
        public required DateTime? DailyLastCompletedOn { get; init; }
        public required int TodoRepeat { get; init; }
        public required int TodoRepeatInterval { get; init; }
        public required int? TodoRepeatAnchorDay { get; init; }
        public required DateTime? TodoRepeatEndDate { get; init; }
        public required DateTime? TodoLastCompletedOn { get; init; }
        public required DateTime? HabitPeriodStart { get; init; }
        public required int? TargetCount { get; init; }
        public required int HabitWeekdays { get; init; }
        public required int ResetPeriod { get; init; }
        public required int Counter { get; init; }
        public required int NegativeCounter { get; init; }
        public required bool TrackPlus { get; init; }
        public required bool TrackMinus { get; init; }
        public required bool IsCompleted { get; init; }
        public required bool IsArchived { get; init; }
        public required DateTimeOffset? DeletedAtUtc { get; init; }

        public static StatsRelevantState From(BoardItemEntity entity) => new()
        {
            Title = entity.Title,
            Tags = entity.Tags,
            Section = entity.Section,
            DailyStartDate = entity.DailyStartDate,
            DailyRepeatType = entity.DailyRepeatType,
            DailyRepeatInterval = entity.DailyRepeatInterval,
            DailyWeekdays = entity.DailyWeekdays,
            DailyLastCompletedOn = entity.DailyLastCompletedOn,
            TodoRepeat = entity.TodoRepeat,
            TodoRepeatInterval = entity.TodoRepeatInterval,
            TodoRepeatAnchorDay = entity.TodoRepeatAnchorDay,
            TodoRepeatEndDate = entity.TodoRepeatEndDate,
            TodoLastCompletedOn = entity.TodoLastCompletedOn,
            HabitPeriodStart = entity.HabitPeriodStart,
            TargetCount = entity.TargetCount,
            HabitWeekdays = entity.HabitWeekdays,
            ResetPeriod = entity.ResetPeriod,
            Counter = entity.Counter,
            NegativeCounter = entity.NegativeCounter,
            TrackPlus = entity.TrackPlus,
            TrackMinus = entity.TrackMinus,
            IsCompleted = entity.IsCompleted,
            IsArchived = entity.IsArchived,
            DeletedAtUtc = entity.DeletedAtUtc
        };
    }

    /// <summary>
    ///     Drops the tracked changes of a mutation that failed to save. The request-scoped context is
    ///     shared with the idempotency service, so a failed entity left tracked would make the next
    ///     <c>SaveChangesAsync</c> in the same request retry the failed update and throw again.
    /// </summary>
    private void DiscardPendingMutationChanges()
    {
        DetachPending<UserActivityEventEntity>();
        DetachPending<BoardItemEntity>();
    }

    private void DetachPending<TEntity>()
        where TEntity : class
    {
        var pending = dbContext.ChangeTracker.Entries<TEntity>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();
        foreach (var entry in pending)
        {
            entry.State = EntityState.Detached;
        }
    }

    /// <summary>
    ///     A concurrent writer changed the row between the expected-version check and the save.
    ///     Read the row as it now exists so the client can resolve the conflict with real data.
    /// </summary>
    private async Task<BoardMutationResult> BuildConflictFromDatabaseAsync(
        Guid userId,
        BoardSection section,
        Guid itemId,
        CancellationToken cancellationToken)
    {
        await using var readDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var fresh = await readDb.BoardItems
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.UserId == userId && x.Section == section && x.Id == itemId && x.DeletedAtUtc == null,
                cancellationToken);
        var model = fresh is null ? null : await ToModelWithDailyStreaksAsync(userId, fresh, cancellationToken);
        return new BoardMutationResult(BoardMutationStatus.Conflict, model);
    }

    private async Task<(BoardItemEntity? Entity, BoardMutationResult? Conflict)> LoadAndCheckAsync(
        Guid userId,
        BoardSection section,
        Guid itemId,
        DateTimeOffset? expected,
        CancellationToken cancellationToken)
    {
        var entity = await FindLiveItemAsync(userId, section, itemId, cancellationToken);
        if (entity is null)
        {
            return (null, null);
        }

        var st = MatchExpected(entity, expected);
        if (st == BoardMutationStatus.Conflict)
        {
            return (null, new BoardMutationResult(
                BoardMutationStatus.Conflict,
                await ToModelWithDailyStreaksAsync(userId, entity, cancellationToken)));
        }

        return (entity, null);
    }
}
