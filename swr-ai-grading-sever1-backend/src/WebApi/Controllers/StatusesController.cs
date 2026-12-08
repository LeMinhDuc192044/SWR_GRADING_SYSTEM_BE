using Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace WebApi.Controllers;

[ApiController]
[Route("api/statuses")]
public class StatusesController : ControllerBase
{
    private readonly IStatusSyncService _service;

    public StatusesController(IStatusSyncService service)
    {
        _service = service;
    }

    // Applies the date driven status rules now instead of waiting for the daily background run.
    [HttpPost("sync")]
    [Authorize(Roles = "Admin,Examiner,Manager")]
    public async Task<IActionResult> Sync(CancellationToken ct)
    {
        var result = await _service.SyncAsync(ct);
        return result.IsSuccess
            ? Ok(ApiResponse.Success(result.Data))
            : BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));
    }
}
