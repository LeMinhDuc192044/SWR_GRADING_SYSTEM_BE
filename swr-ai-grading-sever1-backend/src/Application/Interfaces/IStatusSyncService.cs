using Application.Common;
using Application.DTOs.Statuses;

namespace Application.Interfaces;

public interface IStatusSyncService
{
    /// <param name="ct">Cancellation token.</param>
    /// <param name="asOfDate">
    /// The date to treat as today instead of the current Vietnam date. Used by the test endpoint so
    /// date driven transitions can be exercised without waiting for the calendar; the daily run
    /// leaves it null.
    /// </param>
    Task<Result<StatusSyncResultDto>> SyncAsync(CancellationToken ct = default, DateOnly? asOfDate = null);
}
