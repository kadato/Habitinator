using System.Collections.Frozen;

using App.Shared.RCL;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Data;

using Microsoft.EntityFrameworkCore;

namespace App.Web.Services;

public sealed partial class BoardPersistenceService
{
    private async Task UpdateSortOrderIfNeededAsync(
        Guid userId,
        BoardSection section,
        BoardItemEntity entity,
        double? sortOrder,
        CancellationToken cancellationToken)
    {
        if (!sortOrder.HasValue)
        {
            return;
        }

        entity.SortOrder = sortOrder.Value;
        var needsRebalance = await dbContext.BoardItems
            .AnyAsync(x => x.UserId == userId
                        && x.Section == section
                        && x.DeletedAtUtc == null
                        && x.Id != entity.Id
                        && Math.Abs(x.SortOrder - sortOrder.Value) < 1e-9,
                      cancellationToken);
        if (needsRebalance)
        {
            await RebalanceSortOrdersAsync(userId, section, cancellationToken);
        }
    }

    private async Task<double> GetInitialSortOrderAsync(Guid userId, BoardSection section, CancellationToken cancellationToken)
    {
        var min = await dbContext.BoardItems
            .Where(x => x.UserId == userId && x.Section == section && x.DeletedAtUtc == null)
            .Select(x => (double?)x.SortOrder)
            .MinAsync(cancellationToken);
        return BoardItemReorder.SortOrderForNewItem(min);
    }

    private async Task RebalanceSortOrdersAsync(Guid userId, BoardSection section, CancellationToken cancellationToken)
    {
        var items = await dbContext.BoardItems
            .Where(x => x.UserId == userId && x.Section == section && x.DeletedAtUtc == null)
            .OrderBy(x => x.SortOrder)
            .ThenBy(x => x.CreatedAtUtc)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

        var seq = 1.0;
        var utcNow = BoardTimestamps.UtcNow();
        foreach (var item in items)
        {
            // Only rows whose order changed. Touching every row bumps
            // UpdatedAtUtc for the whole section and forces a full-section sync.
            if (Math.Abs(item.SortOrder - seq) > 1e-9)
            {
                item.SortOrder = seq;
                item.UpdatedAtUtc = utcNow;
            }

            seq += 1.0;
        }
    }
}
