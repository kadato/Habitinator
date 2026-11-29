using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services;

/// <summary>
/// Offline statistics fallback. The client computes from its local mirror. A host without a
/// local event store returns null so the caller can show its normal error state.
/// </summary>
public interface IOfflineStatisticsProvider
{
    Task<ActivityOverviewDto?> TryBuildOverviewAsync(
        string? periodKey,
        string? tag,
        CancellationToken cancellationToken = default);
}
