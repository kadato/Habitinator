using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;
using App.Shared.RCL.Services.Remote;

using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

namespace App.Shared.Tests;

/// <summary>Tests the shared local-first core against a scripted HTTP board API. Covers outbox drain, delta pull, and 409 LWW.</summary>
public sealed class LocalFirstBoardSyncTests
{
    [Fact]
    public async Task DrainCreateAsync_PersistsServerFieldsAndEmptiesOutbox()
    {
        var harness = new Harness();
        var id = Guid.NewGuid();
        var serverTime = DateTimeOffset.UtcNow;
        await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", id, CancellationToken.None);
        harness.Server.Responder = _ => JsonResponse(
            HttpStatusCode.OK,
            new HabitItem
            {
                Id = id,
                Title = "Read",
                ServerUpdatedAtUtc = serverTime,
                CreatedAtUtc = serverTime,
                SortOrder = 1,
            });

        var drained = await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None);

        drained.Should().BeTrue();
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().BeEmpty();
        var row = await harness.Store.FindItemAsync(Harness.UserKey, id);
        Assert.NotNull(row);
        row.ServerUpdatedAtUtc.Should().Be(serverTime);
        row.AwaitingServerCreate.Should().BeFalse();
    }

    [Fact]
    public async Task DrainRetroBatchAsync_SendsSameDayCompletionsConcurrently()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var yesterday = today.AddDays(-1);
        var created = DateTimeOffset.UtcNow.AddMinutes(-5);
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToList();
        foreach (var id in ids)
        {
            await harness.Store.UpsertItemAsync(
                BoardLocalRow.FromModel(Harness.UserKey,
                    new DailyItem
                    {
                        Id = id,
                        Title = $"Daily {id:N}",
                        DailyStartDate = today.AddDays(-10),
                        ServerUpdatedAtUtc = created,
                        CreatedAtUtc = created,
                    }, false), ct);
            await harness.Board.CompleteDailyForDateAsync(id, yesterday, ct);
        }

        var inFlight = 0;
        var peakInFlight = 0;
        var allArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Server.AsyncResponder = async request =>
        {
            var current = Interlocked.Increment(ref inFlight);
            Interlocked.Exchange(ref peakInFlight, Math.Max(Volatile.Read(ref peakInFlight), current));

            // Hold each request until all of them have started. A serial drain
            // never releases the first request and times out below.
            if (current == ids.Count)
            {
                allArrived.TrySetResult();
            }

            await allArrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Interlocked.Decrement(ref inFlight);

            var id = Guid.Parse(request.RequestUri!.Segments[^2].TrimEnd('/'));
            return JsonResponse(HttpStatusCode.OK, new DailyItem
            {
                Id = id,
                Title = "Done",
                DailyLastCompletedOn = yesterday,
                ServerUpdatedAtUtc = created.AddMinutes(1),
                CreatedAtUtc = created,
            });
        };

        var drained = await harness.Board.TryDrainRetroCompletionBatchAsync(
            LocalFirstBoardDataService.RetroCompletionBatchMaxSize, ct);

        drained.Should().Be(ids.Count);
        peakInFlight.Should().Be(ids.Count);
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().BeEmpty();
    }

    [Fact]
    public async Task DrainRetroBatchAsync_StopsAtTheFirstNonCompletionOperation()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var yesterday = today.AddDays(-1);
        var created = DateTimeOffset.UtcNow.AddMinutes(-5);
        var dailyId = Guid.NewGuid();
        await harness.Store.UpsertItemAsync(
            BoardLocalRow.FromModel(Harness.UserKey,
                new DailyItem
                {
                    Id = dailyId,
                    Title = "Water",
                    DailyStartDate = today.AddDays(-10),
                    ServerUpdatedAtUtc = created,
                    CreatedAtUtc = created,
                }, false), ct);

        await harness.Board.RenameItemAsync(BoardSection.Daily, dailyId, "Water plants", ct);
        await harness.Board.CompleteDailyForDateAsync(dailyId, yesterday, ct);
        await harness.Board.CompleteDailyForDateAsync(dailyId, yesterday.AddDays(-1), ct);

        var drained = await harness.Board.TryDrainRetroCompletionBatchAsync(
            LocalFirstBoardDataService.RetroCompletionBatchMaxSize, ct);

        // The first queued operation is a rename, so the batch leaves all work
        // to the ordered drain.
        drained.Should().Be(0);
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().HaveCount(3);
    }

    [Fact]
    public async Task DrainIndependentBatchAsync_SendsSameKindOpsOnDistinctItemsConcurrently()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var created = DateTimeOffset.UtcNow.AddMinutes(-5);
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToList();
        foreach (var id in ids)
        {
            await harness.Store.UpsertItemAsync(
                BoardLocalRow.FromModel(Harness.UserKey,
                    new TodoItem
                    {
                        Id = id,
                        Title = $"Todo {id:N}",
                        ServerUpdatedAtUtc = created,
                        CreatedAtUtc = created,
                    }, false), ct);
            await harness.Board.ArchiveItemAsync(BoardSection.Todo, id, ct);
        }

        var inFlight = 0;
        var peakInFlight = 0;
        var allArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Server.AsyncResponder = async request =>
        {
            var current = Interlocked.Increment(ref inFlight);
            Interlocked.Exchange(ref peakInFlight, Math.Max(Volatile.Read(ref peakInFlight), current));
            if (current == ids.Count)
            {
                allArrived.TrySetResult();
            }

            await allArrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Interlocked.Decrement(ref inFlight);

            var id = Guid.Parse(request.RequestUri!.Segments[^2].TrimEnd('/'));
            return JsonResponse(HttpStatusCode.OK, new TodoItem
            {
                Id = id,
                Title = "Archived",
                IsArchived = true,
                ServerUpdatedAtUtc = created.AddMinutes(1),
                CreatedAtUtc = created,
            });
        };

        var drained = await harness.Board.TryDrainIndependentBatchAsync(
            LocalFirstBoardDataService.IndependentBatchMaxSize, ct);

        drained.Should().Be(ids.Count);
        peakInFlight.Should().Be(ids.Count);
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().BeEmpty();
    }

    [Fact]
    public async Task DrainRetroBatchAsync_DoesNotMixDifferentDays()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var created = DateTimeOffset.UtcNow.AddMinutes(-5);
        var dailyId = Guid.NewGuid();
        await harness.Store.UpsertItemAsync(
            BoardLocalRow.FromModel(Harness.UserKey,
                new DailyItem
                {
                    Id = dailyId,
                    Title = "Water",
                    DailyStartDate = today.AddDays(-10),
                    ServerUpdatedAtUtc = created,
                    CreatedAtUtc = created,
                }, false), ct);

        await harness.Board.CompleteDailyForDateAsync(dailyId, today.AddDays(-1), ct);
        await harness.Board.CompleteDailyForDateAsync(dailyId, today.AddDays(-2), ct);

        var drained = await harness.Board.TryDrainRetroCompletionBatchAsync(
            LocalFirstBoardDataService.RetroCompletionBatchMaxSize, ct);

        drained.Should().Be(0);
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().HaveCount(2);
    }

    [Fact]
    public async Task PullMirrorAsync_StaleFullMirrorWithPendingOperation_StillPullsDeltaAndPreservesLocalRow()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var pendingId = Guid.NewGuid();
        var ghostId = Guid.NewGuid();
        var deltaId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        await harness.Store.UpsertItemAsync(
            BoardLocalRow.FromModel(Harness.UserKey, new TodoItem
            {
                Id = pendingId,
                Title = "Before edit",
                ServerUpdatedAtUtc = now.AddHours(-2),
                CreatedAtUtc = now.AddHours(-2),
            }, false), ct);
        await harness.Store.UpsertItemAsync(
            BoardLocalRow.FromModel(Harness.UserKey, new TodoItem
            {
                Id = ghostId,
                Title = "Ghost",
                ServerUpdatedAtUtc = now.AddHours(-2),
                CreatedAtUtc = now.AddHours(-2),
            }, false), ct);
        await harness.Board.RenameItemAsync(BoardSection.Todo, pendingId, "Local edit", ct);

        await harness.Store.SetMetaAsync(new BoardStoreMeta
        {
            BoundUserKey = Harness.UserKey,
            LastSyncCursorUtc = now.AddHours(-1).ToString("O"),
            LastFullMirrorUtc = now.AddHours(-25)
        }, ct);

        var hitPaths = new List<string>();
        harness.Server.Responder = request =>
        {
            hitPaths.Add(request.RequestUri!.AbsolutePath);
            if (request.RequestUri.AbsolutePath.EndsWith("/api/board/sync", StringComparison.Ordinal))
            {
                return JsonResponse(HttpStatusCode.OK, new BoardSyncDelta(
                    [new BoardSyncItem(BoardSection.Todo, new TodoItem
                    {
                        Id = deltaId,
                        Title = "From delta",
                        ServerUpdatedAtUtc = now,
                        CreatedAtUtc = now,
                    })],
                    [],
                    now.ToString("O")));
            }

            return JsonResponse(HttpStatusCode.OK, new BoardSnapshot([], [], [
                new TodoItem
                {
                    Id = pendingId,
                    Title = "Server edit",
                    ServerUpdatedAtUtc = now.AddMinutes(1),
                    CreatedAtUtc = now.AddHours(-2),
                },
                new TodoItem
                {
                    Id = deltaId,
                    Title = "From delta",
                    ServerUpdatedAtUtc = now,
                    CreatedAtUtc = now,
                }
            ]));
        };

        var ok = await harness.Board.TryPullRemoteMirrorAsync(ct);

        ok.Should().BeTrue();
        hitPaths.Should().Contain(p => p.EndsWith("/api/board/sync", StringComparison.Ordinal));
        hitPaths.Should().Contain(p => p.EndsWith("/api/board", StringComparison.Ordinal));
        (await harness.Store.FindItemAsync(Harness.UserKey, pendingId, ct))!.Title
            .Should().Be("Local edit", "the pending outbox operation still owns this row");
        (await harness.Store.FindItemAsync(Harness.UserKey, deltaId, ct)).Should().NotBeNull();
        (await harness.Store.FindItemAsync(Harness.UserKey, ghostId, ct)).Should().BeNull();
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().ContainSingle()
            .Which.Kind.Should().Be(BoardOutboxOperationKind.Rename);
    }

    [Fact]
    public async Task PullMirrorAsync_StaleFullMirrorWithPendingOperation_AppliesDeltaWhenSnapshotFails()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var pendingId = Guid.NewGuid();
        var deltaId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        await harness.Store.UpsertItemAsync(
            BoardLocalRow.FromModel(Harness.UserKey, new TodoItem
            {
                Id = pendingId,
                Title = "Before edit",
                ServerUpdatedAtUtc = now.AddHours(-2),
                CreatedAtUtc = now.AddHours(-2),
            }, false), ct);
        await harness.Board.RenameItemAsync(BoardSection.Todo, pendingId, "Local edit", ct);

        await harness.Store.SetMetaAsync(new BoardStoreMeta
        {
            BoundUserKey = Harness.UserKey,
            LastSyncCursorUtc = now.AddHours(-1).ToString("O"),
            LastFullMirrorUtc = now.AddHours(-25)
        }, ct);

        harness.Server.Responder = request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/api/board/sync", StringComparison.Ordinal))
            {
                return JsonResponse(HttpStatusCode.OK, new BoardSyncDelta(
                    [new BoardSyncItem(BoardSection.Todo, new TodoItem
                    {
                        Id = deltaId,
                        Title = "From delta",
                        ServerUpdatedAtUtc = now,
                        CreatedAtUtc = now,
                    })],
                    [],
                    now.ToString("O")));
            }

            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        };

        var ok = await harness.Board.TryPullRemoteMirrorAsync(ct);

        ok.Should().BeTrue("the delta succeeded even though the snapshot did not");
        (await harness.Store.FindItemAsync(Harness.UserKey, deltaId, ct)).Should().NotBeNull();
        (await harness.Store.FindItemAsync(Harness.UserKey, pendingId, ct))!.Title.Should().Be("Local edit");
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().ContainSingle();
    }

    [Fact]
    public async Task PullMirrorAsync_FreshFullMirrorWithPendingOperation_UsesDeltaOnly()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var pendingId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        await harness.Store.UpsertItemAsync(
            BoardLocalRow.FromModel(Harness.UserKey, new TodoItem
            {
                Id = pendingId,
                Title = "Before edit",
                ServerUpdatedAtUtc = now.AddHours(-2),
                CreatedAtUtc = now.AddHours(-2),
            }, false), ct);
        await harness.Board.RenameItemAsync(BoardSection.Todo, pendingId, "Local edit", ct);

        await harness.Store.SetMetaAsync(new BoardStoreMeta
        {
            BoundUserKey = Harness.UserKey,
            LastSyncCursorUtc = now.AddHours(-1).ToString("O"),
            LastFullMirrorUtc = now
        }, ct);

        var hitPaths = new List<string>();
        harness.Server.Responder = request =>
        {
            hitPaths.Add(request.RequestUri!.AbsolutePath);
            return JsonResponse(HttpStatusCode.OK, new BoardSyncDelta([], [], now.ToString("O")));
        };

        var ok = await harness.Board.TryPullRemoteMirrorAsync(ct);

        ok.Should().BeTrue();
        hitPaths.Should().ContainSingle().Which.Should().EndWith("/api/board/sync");
        (await harness.Store.FindItemAsync(Harness.UserKey, pendingId, ct))!.Title.Should().Be("Local edit");
    }

    [Fact]
    public async Task PullMirrorAsync_StaleFullMirror_PullsSnapshotAndDropsGhosts()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var ghostId = Guid.NewGuid();
        var current = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Current",
        };
        await harness.Store.UpsertItemAsync(
            BoardLocalRow.FromModel(Harness.UserKey, new HabitItem
            {
                Id = ghostId,
                Title = "Ghost",
            }, false), ct);
        await harness.Store.SetMetaAsync(new BoardStoreMeta
        {
            BoundUserKey = Harness.UserKey,
            LastSyncCursorUtc = DateTimeOffset.UtcNow.AddHours(-1).ToString("O")
        }, ct);
        var hitPaths = new List<string>();
        var syncCursor = DateTimeOffset.UtcNow.ToString("O");
        harness.Server.Responder = request =>
        {
            hitPaths.Add(request.RequestUri!.AbsolutePath);
            if (request.RequestUri.AbsolutePath.EndsWith("/api/board/sync", StringComparison.Ordinal))
            {
                return JsonResponse(HttpStatusCode.OK, new BoardSyncDelta([], [], syncCursor));
            }

            return JsonResponse(HttpStatusCode.OK, new BoardSnapshot([current], [], []));
        };

        var ok = await harness.Board.TryPullRemoteMirrorAsync(ct);

        ok.Should().BeTrue();
        hitPaths.Should().Contain(p => p.EndsWith("/api/board/sync", StringComparison.Ordinal));
        hitPaths.Should().Contain(p => p.EndsWith("/api/board", StringComparison.Ordinal));
        (await harness.Store.FindItemAsync(Harness.UserKey, ghostId, ct)).Should().BeNull();
        (await harness.Board.GetSnapshotAsync(ct)).Habits.Should().ContainSingle(x => x.Id == current.Id);
    }

    [Fact]
    public async Task PullMirrorAsync_PagedDelta_MergesPagesAndStoresFinalCursor()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        await harness.Store.SetMetaAsync(new BoardStoreMeta
        {
            BoundUserKey = Harness.UserKey,
            LastSyncCursorUtc = DateTimeOffset.UtcNow.AddHours(-1).ToString("O"),
            LastFullMirrorUtc = DateTimeOffset.UtcNow
        }, ct);

        var pageSize = RemoteBoardDataService.SyncPageSize;
        var firstPage = Enumerable.Range(0, pageSize)
            .Select(i => new BoardSyncItem(BoardSection.Todo, new TodoItem
            {
                Id = Guid.NewGuid(),
                Title = $"Paged {i}",
            }))
            .ToList();
        var lastItem = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Paged last",
        };
        var cursor1 = DateTimeOffset.UtcNow.ToString("O");
        var cursor2 = DateTimeOffset.UtcNow.AddMinutes(1).ToString("O");
        var calls = 0;
        harness.Server.Responder = request =>
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/api/board/sync", StringComparison.Ordinal))
            {
                return JsonResponse(HttpStatusCode.OK, new BoardSnapshot([], [], []));
            }

            calls++;
            return calls == 1
                ? JsonResponse(HttpStatusCode.OK, new BoardSyncDelta(firstPage, [], cursor1))
                : JsonResponse(HttpStatusCode.OK, new BoardSyncDelta([new BoardSyncItem(BoardSection.Todo, lastItem)], [], cursor2));
        };

        var ok = await harness.Board.TryPullRemoteMirrorAsync(ct);

        ok.Should().BeTrue();
        calls.Should().Be(2);
        (await harness.Board.GetSnapshotAsync(ct)).Todos.Should().HaveCount(pageSize + 1);
        (await harness.Store.GetMetaAsync()).LastSyncCursorUtc.Should().Be(cursor2);
    }

    [Fact]
    public async Task PullMirrorAsync_TruncatedSnapshot_KeepsMirrorAndResetsCursor()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var local = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Local",
        };
        await harness.Store.UpsertItemAsync(
            BoardLocalRow.FromModel(Harness.UserKey, local, false), ct);
        harness.Server.Responder = _ => JsonResponse(
            HttpStatusCode.OK,
            new BoardSnapshot([], [], [], Truncated: true));

        var ok = await harness.Board.TryPullRemoteMirrorAsync(ct);

        ok.Should().BeFalse();
        (await harness.Board.GetSnapshotAsync(ct)).Habits.Should().ContainSingle(x => x.Id == local.Id);
        var meta = await harness.Store.GetMetaAsync(ct);
        meta.LastSyncCursorUtc.Should().Be(DateTimeOffset.MinValue.ToString("O"));
        meta.LastFullMirrorUtc.Should().NotBeNull();
    }

    [Fact]
    public async Task PullMirrorAsync_FreshFullMirror_UsesDelta()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var current = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Current",
        };
        await harness.Store.UpsertItemAsync(
            BoardLocalRow.FromModel(Harness.UserKey, current, false), ct);
        await harness.Store.SetMetaAsync(new BoardStoreMeta
        {
            BoundUserKey = Harness.UserKey,
            LastSyncCursorUtc = DateTimeOffset.UtcNow.AddHours(-1).ToString("O"),
            LastFullMirrorUtc = DateTimeOffset.UtcNow
        }, ct);
        var hitPaths = new List<string>();
        var nextCursor = DateTimeOffset.UtcNow.ToString("O");
        harness.Server.Responder = request =>
        {
            hitPaths.Add(request.RequestUri!.AbsolutePath);
            return JsonResponse(
                HttpStatusCode.OK,
                new BoardSyncDelta([], [], nextCursor));
        };

        var ok = await harness.Board.TryPullRemoteMirrorAsync(ct);

        ok.Should().BeTrue();
        hitPaths.Should().ContainSingle().Which.Should().EndWith("/api/board/sync");
        (await harness.Board.GetSnapshotAsync(ct)).Habits.Should().ContainSingle(x => x.Id == current.Id);
    }

    [Fact]
    public async Task DrainUpdateAsync_ServerGone_DropsGhostRowAndRefreshesMirror()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var ghostId = Guid.NewGuid();
        var current = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Current",
        };
        await harness.Store.UpsertItemAsync(
            BoardLocalRow.FromModel(Harness.UserKey, new HabitItem
            {
                Id = ghostId,
                Title = "Ghost",
            }, false), ct);
        await harness.Store.UpsertItemAsync(
            BoardLocalRow.FromModel(Harness.UserKey, current, false), ct);
        var payload = JsonSerializer.Serialize(
            new UpdateHabitOutboxPayload(ghostId, "Ghost", null, null, true, true, HabitResetPeriod.Daily, 0, 0, null),
            BoardOutboxJson.Options);
        await harness.Store.EnqueueOutboxAsync(new BoardOutboxEntry
        {
            OperationId = Guid.NewGuid(),
            UserKey = Harness.UserKey,
            Kind = BoardOutboxOperationKind.UpdateHabit,
            PayloadJson = payload,
            CreatedAtUtc = DateTime.UtcNow,
        }, ct);
        harness.Server.Responder = request => request.RequestUri!.AbsolutePath.Contains("/api/board/habits/", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : JsonResponse(HttpStatusCode.OK, new BoardSnapshot([current], [], []));

        var drained = await harness.Board.TryDrainOneOutboxOperationAsync(ct);

        drained.Should().BeTrue();
        (await harness.Store.FindItemAsync(Harness.UserKey, ghostId, ct)).Should().BeNull();
        (await harness.Board.GetSnapshotAsync(ct)).Habits.Should().ContainSingle(x => x.Id == current.Id);
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().BeEmpty();
    }

    [Fact]
    public async Task GetPendingOutboxCountAsync_CountsQueuedOperations()
    {
        var harness = new Harness();
        (await harness.Board.GetPendingOutboxCountAsync(CancellationToken.None)).Should().Be(0);

        await harness.Board.CreateItemAsync(BoardSection.Habit, "Queued", Guid.NewGuid(), CancellationToken.None);

        (await harness.Board.GetPendingOutboxCountAsync(CancellationToken.None)).Should().Be(1);
    }

    [Fact]
    public async Task PullMirrorAsync_SnapshotThenDeltaAppliesUpsertsDeletesAndCursor()
    {
        var harness = new Harness();
        var kept = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Kept",
            ServerUpdatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-10),
            CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-10),
            SortOrder = 1,
        };
        var added = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Added",
            ServerUpdatedAtUtc = DateTimeOffset.UtcNow,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            SortOrder = 2,
        };
        var nextCursor = DateTimeOffset.UtcNow.ToString("O");
        harness.Server.Responder = request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/api/board/sync", StringComparison.Ordinal))
            {
                return JsonResponse(
                    HttpStatusCode.OK,
                    new BoardSyncDelta(
                        [new BoardSyncItem(BoardSection.Todo, added)],
                        [kept.Id],
                        nextCursor));
            }

            return JsonResponse(HttpStatusCode.OK, new BoardSnapshot([], [], [kept]));
        };

        var first = await harness.Board.TryPullRemoteMirrorAsync(CancellationToken.None);
        first.Should().BeTrue();
        (await harness.Board.GetSnapshotAsync(CancellationToken.None)).Todos.Should().ContainSingle(x => x.Id == kept.Id);

        var second = await harness.Board.TryPullRemoteMirrorAsync(CancellationToken.None);
        second.Should().BeTrue();
        var snapshot = await harness.Board.GetSnapshotAsync(CancellationToken.None);
        snapshot.Todos.Should().ContainSingle(x => x.Id == added.Id);
        (await harness.Store.GetMetaAsync()).LastSyncCursorUtc.Should().Be(nextCursor);
    }

    [Fact]
    public async Task DrainConflictAsync_LocalNewerKeepsDeviceVersionAndRetries()
    {
        var harness = new Harness();
        var id = Guid.NewGuid();
        await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", id, CancellationToken.None);
        var staleServer = new HabitItem
        {
            Id = id,
            Title = "Server title",
            ServerUpdatedAtUtc = DateTimeOffset.UtcNow.AddHours(-1),
            CreatedAtUtc = DateTimeOffset.UtcNow.AddHours(-1),
            SortOrder = 1,
        };
        harness.Server.Responder = _ => ConflictResponse(staleServer);

        var conflicted = await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None);

        conflicted.Should().BeFalse();
        var pending = await harness.Store.ListOutboxAsync(Harness.UserKey);
        pending.Should().ContainSingle();
        pending[0].AttemptCount.Should().Be(1);

        // The remapped retry waits out backoff instead of hot-looping.
        (await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None)).Should().BeFalse();

        var serverTime = DateTimeOffset.UtcNow;
        harness.Server.Responder = _ => JsonResponse(
            HttpStatusCode.OK,
            new HabitItem
            {
                Id = id,
                Title = "Read",
                ServerUpdatedAtUtc = serverTime,
                CreatedAtUtc = serverTime,
                SortOrder = 1,
            });
        pending[0].LastAttemptUtc = DateTime.UtcNow.AddMinutes(-10);
        await harness.Store.UpdateOutboxAsync(pending[0], CancellationToken.None);
        var retried = await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None);

        retried.Should().BeTrue();
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().BeEmpty();
    }

    [Fact]
    public async Task DrainConflictAsync_ServerNewerKeepsServerVersionAndDropsOp()
    {
        var harness = new Harness();
        var id = Guid.NewGuid();
        await harness.Board.CreateItemAsync(BoardSection.Todo, "Local", id, CancellationToken.None);
        var freshServer = new TodoItem
        {
            Id = id,
            Title = "Server wins",
            ServerUpdatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(5),
            CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(5),
            SortOrder = 1,
        };
        harness.Server.Responder = _ => ConflictResponse(freshServer);

        var conflicted = await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None);

        conflicted.Should().BeFalse();
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().BeEmpty();
        var snapshot = await harness.Board.GetSnapshotAsync(CancellationToken.None);
        snapshot.Todos.Should().ContainSingle(x => x.Id == id && x.Title == "Server wins");
    }

    [Fact]
    public async Task DrainCreateAsync_DeleteDuringInFlightCreateKeepsItemDeletedAndQueuesDelete()
    {
        var harness = new Harness();
        var clientId = Guid.NewGuid();
        var serverId = Guid.NewGuid();
        await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", clientId, CancellationToken.None);

        var createStarted = new TaskCompletionSource();
        var releaseCreate = new TaskCompletionSource();
        var requests = new List<string>();
        harness.Server.AsyncResponder = async request =>
        {
            requests.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            if (request.Method == HttpMethod.Post)
            {
                createStarted.SetResult();
                await releaseCreate.Task;
                var serverTime = DateTimeOffset.UtcNow;
                return JsonResponse(
                    HttpStatusCode.OK,
                    new HabitItem
                    {
                        Id = serverId,
                        Title = "Read",
                        ServerUpdatedAtUtc = serverTime,
                        CreatedAtUtc = serverTime,
                        SortOrder = 1,
                    });
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        };

        var drain = harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None);
        await createStarted.Task;

        (await harness.Board.DeleteItemAsync(BoardSection.Habit, clientId, CancellationToken.None)).Should().BeTrue();
        (await harness.Store.ListItemsAsync(Harness.UserKey, includeArchived: false)).Should().BeEmpty();

        releaseCreate.SetResult();
        (await drain).Should().BeTrue();

        // The acknowledged create must not resurrect the deleted item locally.
        (await harness.Store.ListItemsAsync(Harness.UserKey, includeArchived: false)).Should().BeEmpty();
        var pending = await harness.Store.ListOutboxAsync(Harness.UserKey);
        pending.Should().ContainSingle(x => x.Kind == BoardOutboxOperationKind.Delete);

        (await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None)).Should().BeTrue();

        requests.Should().Contain($"DELETE /api/board/Habit/{serverId}");
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().BeEmpty();
        (await harness.Store.ListItemsAsync(Harness.UserKey, includeArchived: false)).Should().BeEmpty();
    }

    [Fact]
    public async Task DeleteAsync_BeforeCreateDrain_CoalescesCreateAndAllItemOperations()
    {
        var harness = new Harness();
        var id = Guid.NewGuid();
        var calls = 0;
        harness.Server.Responder = _ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        };

        await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", id, CancellationToken.None);
        await harness.Board.RenameItemAsync(BoardSection.Habit, id, "Read more", CancellationToken.None);
        (await harness.Board.DeleteItemAsync(BoardSection.Habit, id, CancellationToken.None)).Should().BeTrue();

        var drained = await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None);

        drained.Should().BeFalse();
        calls.Should().Be(0);
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().BeEmpty();
        (await harness.Store.ListItemsAsync(Harness.UserKey, includeArchived: false)).Should().BeEmpty();
    }

    [Fact]
    public async Task DeleteAsync_AfterFailedCreateAttempt_QueuesDeleteAndResolvesAfterRetry()
    {
        var harness = new Harness();
        var clientId = Guid.NewGuid();
        var serverId = Guid.NewGuid();
        await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", clientId, CancellationToken.None);

        harness.Server.Responder = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        (await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None)).Should().BeFalse();

        (await harness.Board.DeleteItemAsync(BoardSection.Habit, clientId, CancellationToken.None)).Should().BeTrue();
        var pendingAfterDelete = await harness.Store.ListOutboxAsync(Harness.UserKey);
        pendingAfterDelete.Should().HaveCount(2);
        pendingAfterDelete.Should().ContainSingle(x => x.Kind == BoardOutboxOperationKind.Create);
        pendingAfterDelete.Should().ContainSingle(x => x.Kind == BoardOutboxOperationKind.Delete);

        // Move the backoff window into the past so the retry runs now.
        var createOp = pendingAfterDelete.Single(x => x.Kind == BoardOutboxOperationKind.Create);
        createOp.LastAttemptUtc = DateTime.UtcNow.AddMinutes(-1);
        await harness.Store.UpdateOutboxAsync(createOp, CancellationToken.None);

        var requests = new List<string>();
        harness.Server.AsyncResponder = request =>
        {
            requests.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            if (request.Method == HttpMethod.Post)
            {
                var serverTime = DateTimeOffset.UtcNow;
                return Task.FromResult(JsonResponse(
                    HttpStatusCode.OK,
                    new HabitItem
                    {
                        Id = serverId,
                        Title = "Read",
                        ServerUpdatedAtUtc = serverTime,
                        CreatedAtUtc = serverTime,
                        SortOrder = 1,
                    }));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        };

        (await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None)).Should().BeTrue();
        var pendingAfterRetry = await harness.Store.ListOutboxAsync(Harness.UserKey);
        pendingAfterRetry.Should().ContainSingle(x => x.Kind == BoardOutboxOperationKind.Delete);
        (await harness.Store.ListItemsAsync(Harness.UserKey, includeArchived: false)).Should().BeEmpty();

        (await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None)).Should().BeTrue();

        requests.Should().Contain($"DELETE /api/board/Habit/{serverId}");
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().BeEmpty();
        (await harness.Store.ListItemsAsync(Harness.UserKey, includeArchived: false)).Should().BeEmpty();
    }

    [Fact]
    public async Task ConflictKeepServer_PersistsTheLosingVersionInTheJournal()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var id = Guid.NewGuid();
        var baseTime = DateTimeOffset.UtcNow.AddHours(-2);
        await harness.Store.UpsertItemAsync(
            BoardLocalRow.FromModel(Harness.UserKey, new TodoItem
            {
                Id = id,
                Title = "Base title",
                ServerUpdatedAtUtc = baseTime,
                CreatedAtUtc = baseTime,
            }, false), ct);
        await harness.Board.UpdateTodoAsync(
            id,
            new UpdateTodoArgs("Local title", null, null, null, null),
            ct);

        harness.Server.Responder = _ => ConflictResponse(new TodoItem
        {
            Id = id,
            Title = "Server title",
            ServerUpdatedAtUtc = DateTimeOffset.UtcNow.AddHours(1),
            CreatedAtUtc = baseTime,
        });

        (await harness.Board.TryDrainOneOutboxOperationAsync(ct)).Should().BeFalse();

        var journal = await harness.Board.GetConflictJournalAsync(ct);
        var conflict = journal.Should().ContainSingle().Subject;
        conflict.Outcome.Should().Be(BoardSyncConflictOutcome.KeptServer);
        conflict.ConflictId.Should().NotBe(Guid.Empty);
        conflict.LosingItem.Should().NotBeNull();
        conflict.LosingItem.Item.Title.Should().Be("Local title");
        (await harness.Store.FindItemAsync(Harness.UserKey, id, ct))!.Title.Should().Be("Server title");
    }

    [Fact]
    public async Task RestoreConflictVersion_QueuesTheLosingVersionAndClearsTheJournal()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var id = Guid.NewGuid();
        var baseTime = DateTimeOffset.UtcNow.AddHours(-2);
        await harness.Store.UpsertItemAsync(
            BoardLocalRow.FromModel(Harness.UserKey, new TodoItem
            {
                Id = id,
                Title = "Base title",
                ServerUpdatedAtUtc = baseTime,
                CreatedAtUtc = baseTime,
            }, false), ct);
        await harness.Board.UpdateTodoAsync(
            id,
            new UpdateTodoArgs("Local title", null, null, null, null),
            ct);
        harness.Server.Responder = _ => ConflictResponse(new TodoItem
        {
            Id = id,
            Title = "Server title",
            ServerUpdatedAtUtc = DateTimeOffset.UtcNow.AddHours(1),
            CreatedAtUtc = baseTime,
        });
        (await harness.Board.TryDrainOneOutboxOperationAsync(ct)).Should().BeFalse();
        var conflict = (await harness.Board.GetConflictJournalAsync(ct)).Should().ContainSingle().Subject;

        var restored = await harness.Board.RestoreConflictVersionAsync(conflict.ConflictId, ct);

        restored.Should().BeTrue();
        (await harness.Store.FindItemAsync(Harness.UserKey, id, ct))!.Title.Should().Be("Local title");
        var pending = await harness.Store.ListOutboxAsync(Harness.UserKey);
        pending.Should().ContainSingle().Which.Kind.Should().Be(BoardOutboxOperationKind.UpdateTodo);
        (await harness.Board.GetConflictJournalAsync(ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task DrainConflictAsync_KeepsDeviceVersionWhenServerClockRunsAhead()
    {
        var harness = new Harness();
        var id = Guid.NewGuid();
        await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", id, CancellationToken.None);

        // The server clock runs two hours ahead. Its row was last updated five minutes ago in
        // server time, which is older than the local edit in real time.
        var serverNow = DateTimeOffset.UtcNow.AddHours(2);
        var serverItem = new HabitItem
        {
            Id = id,
            Title = "Server title",
            ServerUpdatedAtUtc = serverNow.AddMinutes(-5),
            CreatedAtUtc = serverNow.AddDays(-1),
            SortOrder = 1,
        };
        harness.Server.Responder = _ =>
        {
            var response = ConflictResponse(serverItem);
            response.Headers.Date = serverNow;
            return response;
        };

        var conflicted = await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None);

        conflicted.Should().BeFalse();
        var pending = await harness.Store.ListOutboxAsync(Harness.UserKey);
        pending.Should().ContainSingle(x => x.Kind == BoardOutboxOperationKind.Create);
        pending[0].AttemptCount.Should().Be(1);
    }

    [Fact]
    public async Task DrainConflictAsync_KeepsServerVersionWhenServerEditIsNewerDespiteSkew()
    {
        var harness = new Harness();
        var id = Guid.NewGuid();
        await harness.Board.CreateItemAsync(BoardSection.Todo, "Local", id, CancellationToken.None);

        // The server clock runs two hours behind. Its row was updated five minutes after the
        // local edit in real time, so the server version must win once the skew is corrected.
        var serverNow = DateTimeOffset.UtcNow.AddHours(-2);
        var serverItem = new TodoItem
        {
            Id = id,
            Title = "Server wins",
            ServerUpdatedAtUtc = serverNow.AddMinutes(5),
            CreatedAtUtc = serverNow.AddDays(-1),
            SortOrder = 1,
        };
        harness.Server.Responder = _ =>
        {
            var response = ConflictResponse(serverItem);
            response.Headers.Date = serverNow;
            return response;
        };

        var conflicted = await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None);

        conflicted.Should().BeFalse();
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().BeEmpty();
        var row = await harness.Store.FindItemAsync(Harness.UserKey, id);
        row.Should().NotBeNull();
        row.Title.Should().Be("Server wins");
    }

    [Fact]
    public async Task DrainConflictAsync_KeepServerRebasesNewerPendingOperationsForTheSameItem()
    {
        var harness = new Harness();
        var id = Guid.NewGuid();
        var v1 = DateTimeOffset.UtcNow.AddMinutes(-10);
        await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", id, CancellationToken.None);
        harness.Server.Responder = _ => JsonResponse(
            HttpStatusCode.OK,
            new HabitItem
            {
                Id = id,
                Title = "Read",
                ServerUpdatedAtUtc = v1,
                CreatedAtUtc = v1,
                SortOrder = 1,
            });
        (await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None)).Should().BeTrue();

        // A rename and a different edit kind. Same-kind edits coalesce now, so this
        // pair keeps two operations and exercises the rebase path.
        await harness.Board.RenameItemAsync(BoardSection.Habit, id, "Read more", CancellationToken.None);
        await harness.Board.ArchiveItemAsync(BoardSection.Habit, id, CancellationToken.None);

        var v2 = DateTimeOffset.UtcNow.AddMinutes(5);
        var serverItem = new HabitItem
        {
            Id = id,
            Title = "Server title",
            ServerUpdatedAtUtc = v2,
            CreatedAtUtc = v1,
            SortOrder = 1,
        };
        var expectedHeaders = new List<string?>();
        harness.Server.Responder = request =>
        {
            expectedHeaders.Add(request.Headers.TryGetValues("X-Board-Expected-Updated-At-Utc", out var values)
                ? values.FirstOrDefault()
                : null);
            return request.Method == HttpMethod.Put
                ? ConflictResponse(serverItem)
                : JsonResponse(HttpStatusCode.OK, serverItem);
        };

        // The first rename conflicts and the server version wins.
        (await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None)).Should().BeFalse();

        // The newer archive is rebased onto the server version instead of keeping its stale one.
        var pending = await harness.Store.ListOutboxAsync(Harness.UserKey);
        pending.Should().ContainSingle(x => x.Kind == BoardOutboxOperationKind.Archive);
        var payload = JsonSerializer.Deserialize<SectionItemOutboxPayload>(pending[0].PayloadJson, BoardOutboxJson.Options)
                      ?? throw new InvalidOperationException("Archive payload did not deserialize.");
        payload.ExpectedServerUpdatedAtUtc.Should().Be(v2);

        // It now applies cleanly on top of the server version.
        harness.Server.Responder = request =>
        {
            expectedHeaders.Add(request.Headers.TryGetValues("X-Board-Expected-Updated-At-Utc", out var values)
                ? values.FirstOrDefault()
                : null);
            return JsonResponse(HttpStatusCode.OK, serverItem);
        };
        (await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None)).Should().BeTrue();
        expectedHeaders.Should().Contain(v2.ToString("O"));
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().BeEmpty();
    }

    [Fact]
    public async Task DrainSequentialDailyOps_SecondOpUsesFirstAckVersionWithoutConflict()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var id = Guid.NewGuid();
        var v0 = DateTimeOffset.UtcNow.AddMinutes(-10);
        var v1 = v0.AddMinutes(1);
        var v2 = v0.AddMinutes(2);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var yesterday = today.AddDays(-1);
        await harness.Store.UpsertItemAsync(
            BoardLocalRow.FromModel(Harness.UserKey,
                new DailyItem
                {
                    Id = id,
                    Title = "Water",
                    DailyStartDate = today.AddDays(-10),
                    ServerUpdatedAtUtc = v0,
                    CreatedAtUtc = v0,
                }, false), ct);

        var serverVersion = v0;
        var conflicts = 0;
        var expectedHeaders = new List<string?>();
        DailyItem ServerItem(DateTimeOffset v, DateOnly? lastCompleted, bool completed) =>
            new()
            {
                Id = id,
                Title = "Water",
                IsCompleted = completed,
                DailyStartDate = today.AddDays(-10),
                DailyLastCompletedOn = lastCompleted,
                ServerUpdatedAtUtc = v,
                CreatedAtUtc = v0
            };
        harness.Server.Responder = request =>
        {
            expectedHeaders.Add(request.Headers.TryGetValues("X-Board-Expected-Updated-At-Utc", out var values)
                ? values.FirstOrDefault()
                : null);
            var path = request.RequestUri!.AbsolutePath;
            if (!DateTimeOffset.TryParse(expectedHeaders[^1], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var expected) || expected != serverVersion)
            {
                conflicts++;
                return ConflictResponse(ServerItem(serverVersion, null, false));
            }

            if (path.EndsWith("/toggle", StringComparison.Ordinal))
            {
                serverVersion = v1;
                return JsonResponse(HttpStatusCode.OK, ServerItem(v1, today, true));
            }

            serverVersion = v2;
            return JsonResponse(HttpStatusCode.OK, ServerItem(v2, today, true));
        };

        await harness.Board.ToggleItemAsync(BoardSection.Daily, id, ct);
        await harness.Board.CompleteDailyForDateAsync(id, yesterday, ct);

        (await harness.Board.TryDrainOneOutboxOperationAsync(ct)).Should().BeTrue();
        (await harness.Board.TryDrainOneOutboxOperationAsync(ct)).Should().BeTrue();

        conflicts.Should().Be(0);
        expectedHeaders.Should().Contain(v1.ToString("O"));
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().BeEmpty();
    }

    [Fact]
    public async Task DrainFailureAsync_RecordsAttemptCountLastAttemptAndLastError()
    {
        var harness = new Harness();
        await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", Guid.NewGuid(), CancellationToken.None);
        harness.Server.Responder = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);

        var drained = await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None);

        drained.Should().BeFalse();
        var pending = await harness.Store.ListOutboxAsync(Harness.UserKey);
        pending.Should().ContainSingle();
        pending[0].AttemptCount.Should().Be(1);
        pending[0].LastAttemptUtc.Should().NotBeNull();
        pending[0].LastAttemptUtc!.Value.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
        pending[0].LastError.Should().NotBeNullOrWhiteSpace();
        pending[0].LastError.Should().Contain("500");
        (await harness.Board.GetPendingOutboxCountAsync(CancellationToken.None)).Should().Be(1);
    }

    [Fact]
    public async Task DrainFailureAsync_BackoffBlocksImmediateRetryWithoutHttpCall()
    {
        var harness = new Harness();
        await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", Guid.NewGuid(), CancellationToken.None);

        var calls = 0;
        harness.Server.Responder = _ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        };

        (await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None)).Should().BeFalse();
        calls.Should().Be(1);

        // Immediate retry stays inside the backoff window, so no second HTTP call runs.
        (await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None)).Should().BeFalse();
        calls.Should().Be(1);

        // After the window passes the operation retries.
        var pending = await harness.Store.ListOutboxAsync(Harness.UserKey);
        pending.Should().ContainSingle();
        pending[0].LastAttemptUtc = DateTime.UtcNow.AddMinutes(-1);
        await harness.Store.UpdateOutboxAsync(pending[0], CancellationToken.None);

        (await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None)).Should().BeFalse();
        calls.Should().Be(2);
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().ContainSingle(x => x.AttemptCount == 2);
    }

    [Fact]
    public async Task DrainFailureAsync_RepeatedFailuresAccumulateAndStuckHintAppears()
    {
        var harness = new Harness();
        await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", Guid.NewGuid(), CancellationToken.None);
        harness.Server.Responder = _ => new HttpResponseMessage(HttpStatusCode.BadRequest);

        (await harness.Board.TryGetStuckOutboxHintAsync(1, CancellationToken.None)).Should().BeNull();

        (await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None)).Should().BeFalse();
        var first = (await harness.Store.ListOutboxAsync(Harness.UserKey)).Single();
        first.LastAttemptUtc = DateTime.UtcNow.AddMinutes(-1);
        await harness.Store.UpdateOutboxAsync(first, CancellationToken.None);

        (await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None)).Should().BeFalse();
        var pending = await harness.Store.ListOutboxAsync(Harness.UserKey);
        pending.Should().ContainSingle(x => x.AttemptCount == 2);

        var hint = await harness.Board.TryGetStuckOutboxHintAsync(2, CancellationToken.None);
        hint.Should().NotBeNullOrWhiteSpace();
        (await harness.Board.TryGetStuckOutboxHintAsync(3, CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task DrainFailureAsync_ServerErrorIsTransientAndNeverQuarantines()
    {
        var harness = new Harness();
        await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", Guid.NewGuid(), CancellationToken.None);
        harness.Server.Responder = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);

        (await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None)).Should().BeFalse();
        var pending = (await harness.Store.ListOutboxAsync(Harness.UserKey)).Single();
        pending.LastFailureWasTransient.Should().BeTrue();

        pending.AttemptCount = LocalFirstBoardDataService.QuarantineAfterAttempts;
        pending.LastAttemptUtc = DateTime.UtcNow.AddMinutes(-1);
        await harness.Store.UpdateOutboxAsync(pending, CancellationToken.None);

        (await harness.Board.TryGetStuckOutboxHintAsync(
            LocalFirstBoardDataService.QuarantineAfterAttempts, CancellationToken.None)).Should().BeNull(
            "a server outage must not look like a stuck change");
    }

    [Fact]
    public async Task DrainFailureAsync_ClientErrorIsPermanent()
    {
        var harness = new Harness();
        await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", Guid.NewGuid(), CancellationToken.None);
        harness.Server.Responder = _ => new HttpResponseMessage(HttpStatusCode.BadRequest);

        (await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None)).Should().BeFalse();

        var pending = (await harness.Store.ListOutboxAsync(Harness.UserKey)).Single();
        pending.LastFailureWasTransient.Should().BeFalse();
        pending.LastError.Should().Contain("400");
    }

    [Fact]
    public async Task DrainFailureAsync_NetworkExceptionRecordedLikeServerError()
    {
        var harness = new Harness();
        await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", Guid.NewGuid(), CancellationToken.None);
        harness.Server.Responder = _ => throw new HttpRequestException("Network down");

        var drained = await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None);

        drained.Should().BeFalse();
        var pending = await harness.Store.ListOutboxAsync(Harness.UserKey);
        pending.Should().ContainSingle();
        pending[0].AttemptCount.Should().Be(1);
        pending[0].LastError.Should().Contain("Network down");
        pending[0].LastFailureWasTransient.Should().BeTrue();
    }

    [Fact]
    public async Task DrainFailureAsync_UnknownOutboxKindRecordedAsFailure()
    {
        var harness = new Harness();
        await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", Guid.NewGuid(), CancellationToken.None);

        var pending = await harness.Store.ListOutboxAsync(Harness.UserKey);
        pending.Should().ContainSingle();
        pending[0].Kind = (BoardOutboxOperationKind)999;
        pending[0].PayloadJson = "{}";
        await harness.Store.UpdateOutboxAsync(pending[0], CancellationToken.None);

        var drained = await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None);

        drained.Should().BeFalse();
        var after = await harness.Store.ListOutboxAsync(Harness.UserKey);
        after.Should().ContainSingle();
        after[0].AttemptCount.Should().Be(1);
        after[0].LastError.Should().Contain("Unknown outbox kind");
    }

    [Fact]
    public async Task DrainStaleOutbox_KeepsExpiredQuarantinedOperations()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var expiredId = Guid.NewGuid();
        var liveId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        await EnqueueStuckOperationAsync(harness, expiredId, now.AddDays(-90));
        await EnqueueStuckOperationAsync(harness, liveId, now);

        var drained = await harness.Board.TryDrainOneOutboxOperationAsync(ct);

        drained.Should().BeFalse();
        var pending = await harness.Store.ListOutboxAsync(Harness.UserKey);
        pending.Select(x => x.OperationId).Should().BeEquivalentTo([expiredId, liveId]);
    }

    [Fact]
    public async Task DrainStaleOutbox_KeepsAllQuarantinedOperations()
    {
        var harness = new Harness();
        var now = DateTime.UtcNow;
        var ids = Enumerable.Range(0, 105)
            .Select(_ => Guid.NewGuid())
            .ToList();

        for (var i = 0; i < ids.Count; i++)
        {
            await EnqueueStuckOperationAsync(harness, ids[i], now.AddMinutes(-i));
        }

        var drained = await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None);

        drained.Should().BeFalse();
        var pending = await harness.Store.ListOutboxAsync(Harness.UserKey);
        pending.Should().HaveCount(ids.Count);
        pending.Select(x => x.OperationId).Should().BeEquivalentTo(ids);
    }

    [Fact]
    public async Task DrainStaleOutbox_KeepsActiveOperationsRegardlessOfAge()
    {
        var harness = new Harness();
        var activeId = Guid.NewGuid();
        await harness.Store.EnqueueOutboxAsync(new BoardOutboxEntry
        {
            OperationId = activeId,
            UserKey = Harness.UserKey,
            Kind = BoardOutboxOperationKind.Rename,
            PayloadJson = "{}",
            CreatedAtUtc = DateTime.UtcNow.AddDays(-90),
            AttemptCount = 0
        }, CancellationToken.None);
        harness.Server.Responder = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);

        await harness.Board.TryDrainOneOutboxOperationAsync(CancellationToken.None);

        (await harness.Store.ListOutboxAsync(Harness.UserKey))
            .Should().ContainSingle(x => x.OperationId == activeId);
    }

    [Fact]
    public async Task LastSyncedTime_PersistsAndRestoresAtStartup()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var stamp = new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);

        await harness.Board.SetLastSyncedUtcAsync(stamp, ct);

        (await harness.Store.GetMetaAsync(ct)).LastSyncedUtc.Should().Be(stamp);

        harness.Status.SetLastSynced(null);
        await harness.Board.EnsureStoreReadyAsync(ct);

        harness.Status.LastSyncedUtc.Should().Be(stamp);
    }

    [Fact]
    public async Task RetryOutboxOperation_ClearsBackoffAndLastError()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        await harness.Board.CreateItemAsync(BoardSection.Todo, "Draft", Guid.NewGuid(), ct);
        var op = (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().ContainSingle().Subject;
        op.AttemptCount = 5;
        op.LastAttemptUtc = DateTime.UtcNow;
        op.LastError = "HTTP 500";
        await harness.Store.UpdateOutboxAsync(op, ct);

        var retried = await harness.Board.RetryOutboxOperationAsync(op.OperationId, ct);

        retried.Should().BeTrue();
        var refreshed = (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().ContainSingle().Subject;
        refreshed.AttemptCount.Should().Be(0);
        refreshed.LastAttemptUtc.Should().BeNull();
        refreshed.LastError.Should().BeNull();
    }

    [Fact]
    public async Task DiscardPendingCreate_RemovesLocalItemAndEveryOperation()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var id = Guid.NewGuid();
        await harness.Store.SetMetaAsync(new BoardStoreMeta
        {
            BoundUserKey = Harness.UserKey,
            LastSyncCursorUtc = DateTimeOffset.UtcNow.ToString("O"),
            LastFullMirrorUtc = DateTimeOffset.UtcNow
        }, ct);
        await harness.Board.CreateItemAsync(BoardSection.Todo, "Draft", id, ct);
        await harness.Board.RenameItemAsync(BoardSection.Todo, id, "Draft renamed", ct);
        var create = (await harness.Store.ListOutboxAsync(Harness.UserKey))
            .Should().ContainSingle(x => x.Kind == BoardOutboxOperationKind.Create).Subject;

        var discarded = await harness.Board.DiscardOutboxOperationAsync(create.OperationId, ct);

        discarded.Should().BeTrue();
        (await harness.Store.FindItemAsync(Harness.UserKey, id, ct)).Should().BeNull();
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().BeEmpty();
        (await harness.Store.GetMetaAsync(ct)).LastSyncCursorUtc.Should().BeNull(
            "the next pull must reconcile anything the skipped deltas hid");
    }

    [Fact]
    public async Task DiscardPendingUpdate_RestoresTheBaseRowAndResetsTheCursor()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        await harness.Store.UpsertItemAsync(
            BoardLocalRow.FromModel(Harness.UserKey, new TodoItem
            {
                Id = id,
                Title = "Original",
                ServerUpdatedAtUtc = now.AddHours(-1),
                CreatedAtUtc = now.AddHours(-1),
            }, false), ct);
        await harness.Store.SetMetaAsync(new BoardStoreMeta
        {
            BoundUserKey = Harness.UserKey,
            LastSyncCursorUtc = now.ToString("O"),
            LastFullMirrorUtc = now
        }, ct);
        await harness.Board.RenameItemAsync(BoardSection.Todo, id, "Edited", ct);
        var op = (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().ContainSingle().Subject;

        var discarded = await harness.Board.DiscardOutboxOperationAsync(op.OperationId, ct);

        discarded.Should().BeTrue();
        (await harness.Store.FindItemAsync(Harness.UserKey, id, ct))!.Title.Should().Be("Original");
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().BeEmpty();
        (await harness.Store.GetMetaAsync(ct)).LastSyncCursorUtc.Should().BeNull();
    }

    [Fact]
    public async Task DiscardPendingOperation_WhileInFlight_IsRefused()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var id = Guid.NewGuid();
        await harness.Board.CreateItemAsync(BoardSection.Todo, "Draft", id, ct);
        var op = (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().ContainSingle().Subject;

        var requestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Server.AsyncResponder = async _ =>
        {
            requestStarted.TrySetResult();
            await releaseRequest.Task.WaitAsync(TimeSpan.FromSeconds(5));
            return JsonResponse(HttpStatusCode.OK, new TodoItem
            {
                Id = id,
                Title = "Draft",
                ServerUpdatedAtUtc = DateTimeOffset.UtcNow,
                CreatedAtUtc = DateTimeOffset.UtcNow,
            });
        };

        var drain = harness.Board.TryDrainOneOutboxOperationAsync(ct);
        await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var discarded = await harness.Board.DiscardOutboxOperationAsync(op.OperationId, ct);

        discarded.Should().BeFalse();
        releaseRequest.TrySetResult();
        (await drain).Should().BeTrue();
        (await harness.Store.FindItemAsync(Harness.UserKey, id, ct)).Should().NotBeNull();
    }

    private static Task EnqueueStuckOperationAsync(Harness harness, Guid id, DateTime lastAttemptUtc) =>
        harness.Store.EnqueueOutboxAsync(new BoardOutboxEntry
        {
            OperationId = id,
            UserKey = Harness.UserKey,
            Kind = BoardOutboxOperationKind.Rename,
            PayloadJson = "{}",
            CreatedAtUtc = lastAttemptUtc.AddMinutes(-5),
            AttemptCount = LocalFirstBoardDataService.QuarantineAfterAttempts,
            LastAttemptUtc = lastAttemptUtc,
            LastError = "500"
        }, CancellationToken.None);

    private static HttpResponseMessage JsonResponse<T>(HttpStatusCode status, T value) =>
        new(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(value, JsonDefaults.Api), Encoding.UTF8, "application/json")
        };

    private static HttpResponseMessage ConflictResponse(BoardItem serverItem) =>
        JsonResponse(HttpStatusCode.Conflict, new { item = serverItem });

    [Fact]
    public async Task DrainConflictAsync_UpdateMergeKeepsServerOnlyFieldsAndDeviceFields()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var id = Guid.NewGuid();
        var baseTime = DateTimeOffset.UtcNow.AddHours(-2);
        await harness.Store.UpsertItemAsync(
            BoardLocalRow.FromModel(Harness.UserKey,
                new TodoItem
                {
                    Id = id,
                    Title = "Base title",
                    SortOrder = 1,
                    ServerUpdatedAtUtc = baseTime,
                    CreatedAtUtc = baseTime,
                }, false), ct);

        await harness.Board.UpdateTodoAsync(
            id,
            new UpdateTodoArgs("Local title", "local note", null, null, null),
            ct);

        harness.Server.Responder = _ => ConflictResponse(new TodoItem
        {
            Id = id,
            Title = "Server title",
            Notes = "server note",
            Tags = "server-tag",
            Priority = BoardPriority.High,
            SortOrder = 9,
            ServerUpdatedAtUtc = baseTime.AddMinutes(30),
            CreatedAtUtc = baseTime,
        });

        var conflicted = await harness.Board.TryDrainOneOutboxOperationAsync(ct);

        conflicted.Should().BeFalse();
        var pending = (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().ContainSingle().Subject;
        var payload = SharedJson.Deserialize<UpdateTodoOutboxPayload>(pending.PayloadJson);
        Assert.NotNull(payload);
        payload.Title.Should().Be("Local title", "both sides changed the title and the device write is newer");
        payload.Notes.Should().Be("local note", "both sides changed the notes and the device write is newer");
        payload.Tags.Should().Be("server-tag", "the device never changed the tags");
        payload.Priority.Should().Be(BoardPriority.High, "the device never changed the priority");
        payload.SortOrder.Should().Be(9, "the device never changed the order");
        payload.ExpectedServerUpdatedAtUtc.Should().Be(baseTime.AddMinutes(30));
    }

    [Fact]
    public async Task DrainConflictAsync_UpdateMergeKeepsDeviceOnlyFieldWhenServerIsNewer()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var id = Guid.NewGuid();
        var baseTime = DateTimeOffset.UtcNow.AddHours(-2);
        await harness.Store.UpsertItemAsync(
            BoardLocalRow.FromModel(Harness.UserKey,
                new TodoItem
                {
                    Id = id,
                    Title = "Base title",
                    SortOrder = 1,
                    ServerUpdatedAtUtc = baseTime,
                    CreatedAtUtc = baseTime,
                }, false), ct);

        await harness.Board.UpdateTodoAsync(
            id,
            new UpdateTodoArgs("Local title", "local note", null, null, null),
            ct);

        harness.Server.Responder = _ => ConflictResponse(new TodoItem
        {
            Id = id,
            Title = "Server title",
            Tags = "server-tag",
            SortOrder = 1,
            ServerUpdatedAtUtc = DateTimeOffset.UtcNow.AddHours(1),
            CreatedAtUtc = baseTime,
        });

        await harness.Board.TryDrainOneOutboxOperationAsync(ct);

        var pending = (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().ContainSingle().Subject;
        var payload = SharedJson.Deserialize<UpdateTodoOutboxPayload>(pending.PayloadJson);
        Assert.NotNull(payload);
        payload.Title.Should().Be("Server title", "the server write is newer");
        payload.Notes.Should().Be("local note", "the server never changed the notes");
        payload.Tags.Should().Be("server-tag", "the server changed the tags");
    }

    [Fact]
    public async Task DrainConflictAsync_TagMergeKeepsDeviceAndServerAdditions()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var id = Guid.NewGuid();
        var baseTime = DateTimeOffset.UtcNow.AddHours(-2);
        await harness.Store.UpsertItemAsync(
            BoardLocalRow.FromModel(Harness.UserKey, new TodoItem
            {
                Id = id,
                Title = "Base title",
                Tags = "base",
                ServerUpdatedAtUtc = baseTime,
                CreatedAtUtc = baseTime,
            }, false), ct);

        await harness.Board.UpdateTodoAsync(
            id,
            new UpdateTodoArgs("Base title", null, "base,local", null, null),
            ct);

        harness.Server.Responder = _ => ConflictResponse(new TodoItem
        {
            Id = id,
            Title = "Base title",
            Tags = "base,server",
            ServerUpdatedAtUtc = DateTimeOffset.UtcNow.AddHours(1),
            CreatedAtUtc = baseTime,
        });

        await harness.Board.TryDrainOneOutboxOperationAsync(ct);

        var pending = (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().ContainSingle().Subject;
        var payload = SharedJson.Deserialize<UpdateTodoOutboxPayload>(pending.PayloadJson);
        Assert.NotNull(payload);
        payload.Tags.Should().Be("base,local,server");
    }

    [Fact]
    public async Task DrainConflictAsync_TagRemovalSurvivesAnUntouchedServerList()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var id = Guid.NewGuid();
        var baseTime = DateTimeOffset.UtcNow.AddHours(-2);
        await harness.Store.UpsertItemAsync(
            BoardLocalRow.FromModel(Harness.UserKey, new TodoItem
            {
                Id = id,
                Title = "Base title",
                Tags = "a,b",
                ServerUpdatedAtUtc = baseTime,
                CreatedAtUtc = baseTime,
            }, false), ct);

        await harness.Board.UpdateTodoAsync(
            id,
            new UpdateTodoArgs("Base title", null, "b", null, null),
            ct);

        harness.Server.Responder = _ => ConflictResponse(new TodoItem
        {
            Id = id,
            Title = "Server title",
            Tags = "a,b",
            ServerUpdatedAtUtc = DateTimeOffset.UtcNow.AddHours(1),
            CreatedAtUtc = baseTime,
        });

        await harness.Board.TryDrainOneOutboxOperationAsync(ct);

        var pending = (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().ContainSingle().Subject;
        var payload = SharedJson.Deserialize<UpdateTodoOutboxPayload>(pending.PayloadJson);
        Assert.NotNull(payload);
        payload.Tags.Should().Be("b");
        payload.Title.Should().Be("Server title", "the device did not change the title");
    }

    [Fact]
    public async Task DrainConflictAsync_ChecklistMergeKeepsBothSidesCheckedRows()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var id = Guid.NewGuid();
        var baseTime = DateTimeOffset.UtcNow.AddHours(-2);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var baseChecklist = DailyChecklistJson.Serialize([
            new DailyChecklistItem(first, "First"),
            new DailyChecklistItem(second, "Second")
        ]);
        await harness.Store.UpsertItemAsync(
            BoardLocalRow.FromModel(Harness.UserKey, new TodoItem
            {
                Id = id,
                Title = "Base title",
                ChecklistJson = baseChecklist,
                ServerUpdatedAtUtc = baseTime,
                CreatedAtUtc = baseTime,
            }, false), ct);

        var localChecklist = DailyChecklistJson.Serialize([
            new DailyChecklistItem(first, "First", true, today),
            new DailyChecklistItem(second, "Second")
        ]);
        await harness.Board.UpdateTodoAsync(
            id,
            new UpdateTodoArgs("Base title", null, null, localChecklist, null),
            ct);

        var serverChecklist = DailyChecklistJson.Serialize([
            new DailyChecklistItem(first, "First"),
            new DailyChecklistItem(second, "Second", true, today)
        ]);
        harness.Server.Responder = _ => ConflictResponse(new TodoItem
        {
            Id = id,
            Title = "Server title",
            ChecklistJson = serverChecklist,
            ServerUpdatedAtUtc = DateTimeOffset.UtcNow.AddHours(1),
            CreatedAtUtc = baseTime,
        });

        await harness.Board.TryDrainOneOutboxOperationAsync(ct);

        var pending = (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().ContainSingle().Subject;
        var payload = SharedJson.Deserialize<UpdateTodoOutboxPayload>(pending.PayloadJson);
        Assert.NotNull(payload);
        var rows = DailyChecklistJson.Parse(payload.ChecklistJson).ToDictionary(row => row.Id);
        rows[first].IsDone.Should().BeTrue();
        rows[second].IsDone.Should().BeTrue();
        payload.Title.Should().Be("Server title");
    }

    [Fact]
    public async Task DrainConflictAsync_RenameSurvivesServerEditToAnotherField()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var id = Guid.NewGuid();
        var baseTime = DateTimeOffset.UtcNow.AddHours(-2);
        await harness.Store.UpsertItemAsync(
            BoardLocalRow.FromModel(Harness.UserKey,
                new TodoItem
                {
                    Id = id,
                    Title = "Base title",
                    ServerUpdatedAtUtc = baseTime,
                    CreatedAtUtc = baseTime,
                }, false), ct);

        await harness.Board.RenameItemAsync(BoardSection.Todo, id, "Local title", ct);

        harness.Server.Responder = _ => ConflictResponse(new TodoItem
        {
            Id = id,
            Title = "Base title",
            Notes = "server note",
            ServerUpdatedAtUtc = DateTimeOffset.UtcNow.AddHours(1),
            CreatedAtUtc = baseTime,
        });

        await harness.Board.TryDrainOneOutboxOperationAsync(ct);

        var pending = (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().ContainSingle().Subject;
        pending.Kind.Should().Be(BoardOutboxOperationKind.Rename);
        pending.AttemptCount.Should().Be(1);
        var payload = SharedJson.Deserialize<RenameOutboxPayload>(pending.PayloadJson);
        Assert.NotNull(payload);
        payload.Title.Should().Be("Local title", "the server changed only the notes");
        payload.ExpectedServerUpdatedAtUtc.Should().NotBe(baseTime);
    }

    [Fact]
    public async Task DrainNext_SkipsAFailedOperationAndDrainsANewerOne()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        await harness.Board.CreateItemAsync(BoardSection.Habit, "First", Guid.NewGuid(), ct);
        var secondId = Guid.NewGuid();
        await harness.Board.CreateItemAsync(BoardSection.Todo, "Second", secondId, ct);

        // Make the habit create unambiguously the older operation.
        var pending = await harness.Store.ListOutboxAsync(Harness.UserKey);
        var habit = pending.Should().ContainSingle(x => x.Kind == BoardOutboxOperationKind.Create
            && SharedJson.Deserialize<CreateOutboxPayload>(x.PayloadJson)!.Section == BoardSection.Habit).Subject;
        habit.CreatedAtUtc = DateTime.UtcNow.AddMinutes(-5);
        await harness.Store.UpdateOutboxAsync(habit, ct);

        var calls = 0;
        harness.Server.Responder = _ =>
        {
            calls++;
            if (calls == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }

            return JsonResponse(HttpStatusCode.OK, new TodoItem
            {
                Id = secondId,
                Title = "Second",
                ServerUpdatedAtUtc = DateTimeOffset.UtcNow,
                CreatedAtUtc = DateTimeOffset.UtcNow,
            });
        };

        var attempted = new HashSet<Guid>();
        var first = await harness.Board.TryDrainNextOutboxOperationAsync(attempted, ct);
        var second = await harness.Board.TryDrainNextOutboxOperationAsync(attempted, ct);

        first.Should().Be(OutboxDrainResult.Failed);
        second.Should().Be(OutboxDrainResult.Drained);
        (await harness.Store.ListOutboxAsync(Harness.UserKey)).Should().ContainSingle()
            .Which.Kind.Should().Be(BoardOutboxOperationKind.Create);
    }

    private sealed class Harness
    {
        public const string UserKey = "SYNCTEST@LOCAL";

        public Harness()
        {
            Server = new ScriptedBoardServer();
            Store = new InMemoryBoardLocalStore();
            Settings = new FakeLocalSettingsStore();
            Status = new BoardSyncStatus();
            var remote = new RemoteBoardDataService(new StubHttpFactory(Server));
            Board = new LocalFirstBoardDataService(
                Store,
                new FakeUserKeys(),
                remote,
                new FakeServices(Settings),
                new TestUserDayService(),
                Status,
                NullLogger<LocalFirstBoardDataService>.Instance);
        }

        public ScriptedBoardServer Server { get; }

        public InMemoryBoardLocalStore Store { get; }

        public FakeLocalSettingsStore Settings { get; }

        public BoardSyncStatus Status { get; }

        public LocalFirstBoardDataService Board { get; }
    }

    private sealed class ScriptedBoardServer : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Responder { get; set; } =
            _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);

        public Func<HttpRequestMessage, Task<HttpResponseMessage>>? AsyncResponder { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            AsyncResponder is null ? Task.FromResult(Responder(request)) : AsyncResponder(request);
    }

    private sealed class StubHttpFactory(ScriptedBoardServer server) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(server) { BaseAddress = new Uri("https://test.local/") };
    }

    private sealed class FakeUserKeys : ICurrentUserKeyProvider
    {
        public Task<string?> GetUserKeyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(Harness.UserKey);

        public Task<bool> HasAuthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    private sealed class FakeServices(FakeLocalSettingsStore settingsStore) : IServiceProvider
    {
        private readonly FakePreferences _prefs = new();

        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(IUserPreferencesService))
            {
                return _prefs;
            }

            return serviceType == typeof(ILocalSettingsStore) ? settingsStore : null;
        }
    }

    private sealed class FakeLocalSettingsStore : ILocalSettingsStore
    {
        private readonly Dictionary<string, string> _values = [with(StringComparer.Ordinal)];

        public string? Read(string key, string? defaultValue = null) =>
            _values.TryGetValue(key, out var value) ? value : defaultValue;

        public void Write(string key, string value) => _values[key] = value;
    }

    private sealed class FakePreferences : IUserPreferencesService
    {
        public event EventHandler? Changed;

        public Task<UserPreferences> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new UserPreferences());

        public Task SaveAsync(UserPreferences preferences, CancellationToken cancellationToken = default)
        {
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }

}
