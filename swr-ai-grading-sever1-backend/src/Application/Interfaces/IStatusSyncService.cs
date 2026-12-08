using Application.Common;
using Application.DTOs.Statuses;

namespace Application.Interfaces;

public interface IStatusSyncService
{
    Task<Result<StatusSyncResultDto>> SyncAsync(CancellationToken ct = default);
}
