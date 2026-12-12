using System.Security.Claims;
using Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WebApi.Common;

namespace WebApi.Controllers;

[ApiController]
[Route("api/given-files")]
[Authorize(Roles = "Admin,Examiner,Manager,Monitor")]
public class GivenFilesController : ControllerBase
{
    private readonly IGivenFileService _service;

    public GivenFilesController(IGivenFileService service) => _service = service;

    [HttpGet]
    public async Task<IActionResult> GetAll(CancellationToken ct)
        => Ok(ApiResponse.Success(await _service.GetAllAsync(ct)));

    [HttpGet("{id:guid}/download")]
    public async Task<IActionResult> Download(Guid id, CancellationToken ct)
    {
        var result = await _service.DownloadAsync(id, ct);
        return result.IsSuccess
            ? File(result.Data!.Content, result.Data.ContentType, result.Data.FileName)
            : result.ToActionResult(this);
    }

    [HttpPost]
    [Authorize(Roles = "Admin,Manager")]
    public async Task<IActionResult> Upload(IFormFile file, [FromForm] string? displayName, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var userId))
            return Unauthorized();

        var result = await _service.UploadAsync(new FormFileDocumentAdapter(file), displayName, userId, ct);
        return result.ToActionResult(this, StatusCodes.Status201Created);
    }

    [HttpPut("{id:guid}/current")]
    [Authorize(Roles = "Admin,Manager")]
    public async Task<IActionResult> SetCurrent(Guid id, CancellationToken ct)
        => (await _service.SetCurrentAsync(id, ct)).ToActionResult(this);
}
