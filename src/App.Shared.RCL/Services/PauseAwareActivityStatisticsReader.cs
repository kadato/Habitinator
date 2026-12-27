using App.Shared.RCL.Models;
using App.Shared.RCL.Services.Board.Local;
using App.Shared.RCL.Services.Remote;

using Microsoft.Extensions.DependencyInjection;

namespace App.Shared.RCL.Services;

/// <summary>
/// Routes statistics reads to this device while Data saver is on, while offline, while in
/// local-only mode, or as a fallback when the client cannot reach the remote endpoint. Paused,
/// offline, and local-only reads make no network calls and compute from the local mirror and
/// activity log.
/// </summary>
public sealed class PauseAwareActivityStatisticsReader : IActivityStatisticsReader
{
    private readonly RemoteActivityStatisticsReader _remote;
    private readonly OfflineActivityStatisticsProvider _offline;
    private readonly ILocalSettingsStore? _store;
    private readonly IBoardSyncStatus? _syncStatus;
    private readonly ICurrentUserKeyProvider? _users;
    private readonly IClientSessionProvider? _session;

    [ActivatorUtilitiesConstructor]
    public PauseAwareActivityStatisticsReader(
        RemoteActivityStatisticsReader remote,
        OfflineActivityStatisticsProvider offline,
        ILocalSettingsStore? store = null,
        IBoardSyncStatus? syncStatus = null,
        ICurrentUserKeyProvider? users = null)
    {
        _remote = remote;
        _offline = offline;
        _store = store;
        _syncStatus = syncStatus;
        _users = users;
    }

    public PauseAwareActivityStatisticsReader(
        RemoteActivityStatisticsReader remote,
        OfflineActivityStatisticsProvider offline,
        ILocalSettingsStore? store,
        IBoardSyncStatus? syncStatus,
        IClientSessionProvider? session)
    {
        _remote = remote;
        _offline = offline;
        _store = store;
        _syncStatus = syncStatus;
        _session = session;
    }

    private bool IsPaused => BoardSyncPausePreference.IsPausedIn(_store) || (_syncStatus?.IsPaused ?? false);

    private bool ShouldUseOfflineProvider =>
        IsPaused
        || (_syncStatus?.IsOffline ?? false)
        || (_users?.IsLocalOnly ?? false)
        || (_session?.IsLocalOnly ?? false);

    private async Task<T> ReadWithFallbackAsync<T>(
        Func<Task<T>> remoteCall,
        Func<Task<T>> offlineCall,
        CancellationToken cancellationToken)
    {
        if (ShouldUseOfflineProvider)
        {
            return await offlineCall();
        }

        try
        {
            return await remoteCall();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (SignInRequiredException)
        {
            throw;
        }
        catch (Exception)
        {
            return await offlineCall();
        }
    }

    public Task<ActivityDashboardDto> GetDashboardAsync(string? periodKey, string? tag = null,
        CancellationToken cancellationToken = default) =>
        ReadWithFallbackAsync(
            () => _remote.GetDashboardAsync(periodKey, tag, cancellationToken),
            () => _offline.BuildDashboardAsync(periodKey, tag, cancellationToken),
            cancellationToken);

    public Task<DailyContributionsViewDto> GetDailyContributionsAsync(string? periodKey, string? tag = null,
        CancellationToken cancellationToken = default) =>
        ReadWithFallbackAsync(
            () => _remote.GetDailyContributionsAsync(periodKey, tag, cancellationToken),
            () => _offline.BuildDailyContributionsAsync(periodKey, tag, cancellationToken),
            cancellationToken);

    public Task<HabitContributionsViewDto> GetHabitContributionsAsync(string? periodKey, string? tag = null,
        CancellationToken cancellationToken = default) =>
        ReadWithFallbackAsync(
            () => _remote.GetHabitContributionsAsync(periodKey, tag, cancellationToken),
            () => _offline.BuildHabitContributionsAsync(periodKey, tag, cancellationToken),
            cancellationToken);

    public Task<ActivityOverviewDto> GetOverviewAsync(string? periodKey, string? tag = null,
        CancellationToken cancellationToken = default) =>
        ReadWithFallbackAsync(
            () => _remote.GetOverviewAsync(periodKey, tag, cancellationToken),
            () => _offline.BuildOverviewAsync(periodKey, tag, cancellationToken),
            cancellationToken);

    public Task<ActivityDayDetailDto> GetActivityDayDetailAsync(DateOnly day, string? tag = null,
        CancellationToken cancellationToken = default) =>
        ReadWithFallbackAsync(
            () => _remote.GetActivityDayDetailAsync(day, tag, cancellationToken),
            () => _offline.BuildDayDetailAsync(day, tag, cancellationToken),
            cancellationToken);

    public bool TryGetCachedOverview(string? periodKey, string? tag, out ActivityOverviewDto? overview) =>
        _remote.TryGetCachedOverview(periodKey, tag, out overview);

    public bool TryGetCachedDashboard(string? periodKey, string? tag, out ActivityDashboardDto? dashboard) =>
        _remote.TryGetCachedDashboard(periodKey, tag, out dashboard);

    public bool TryGetCachedDailyContributions(string? periodKey, string? tag, out DailyContributionsViewDto? view) =>
        _remote.TryGetCachedDailyContributions(periodKey, tag, out view);

    public bool TryGetCachedHabitContributions(string? periodKey, string? tag, out HabitContributionsViewDto? view) =>
        _remote.TryGetCachedHabitContributions(periodKey, tag, out view);

    public void InvalidateCache()
    {
        _remote.InvalidateCache();
        _offline.InvalidateForTags(null);
    }

    public void MarkStale()
    {
        _remote.MarkStale();
        _offline.InvalidateForTags(null);
    }

    public void ApplyOptimisticActivity(
        ActivityEventType eventType,
        Guid? boardItemId,
        DateOnly localDay,
        int? durationSeconds = null) =>
        _remote.ApplyOptimisticActivity(eventType, boardItemId, localDay, durationSeconds);

    public Task ReconcileAsync(CancellationToken cancellationToken = default) =>
        ShouldUseOfflineProvider ? Task.CompletedTask : _remote.ReconcileAsync(cancellationToken);

    public void InvalidateForTags(IEnumerable<string>? tags)
    {
        _remote.InvalidateForTags(tags);
        _offline.InvalidateForTags(tags);
    }

    public void InvalidateForItem(BoardItem item)
    {
        _remote.InvalidateForItem(item);
        _offline.InvalidateForTags(item.Tags is null ? null : [item.Tags]);
    }
}
