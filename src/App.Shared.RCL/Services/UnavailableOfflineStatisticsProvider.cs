using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services;

/// <summary>Fallback for server prerendering, where no local mirror or event store exists.</summary>
public sealed class UnavailableOfflineStatisticsProvider : IOfflineStatisticsProvider
{
    public Task<ActivityOverviewDto?> TryBuildOverviewAsync(
        string? periodKey,
        string? tag,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<ActivityOverviewDto?>(null);
}
