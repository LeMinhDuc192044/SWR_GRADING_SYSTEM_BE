using System.Security.Claims;
using Application.Common;
using Application.DTOs.FailingRubrics;
using Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WebApi.Common;

namespace WebApi.Controllers;

[ApiController]
[Route("api/failing-rubrics")]
[Authorize(Roles = "Admin,Examiner,Manager,Monitor")]
public sealed class FailingRubricsController : ControllerBase
{
    private readonly IFailingRubricService _service;

    public FailingRubricsController(IFailingRubricService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] PagedRequest request, CancellationToken ct) =>
        Ok(ApiResponse.Success(await _service.GetAllAsync(request, ct)));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct) =>
        (await _service.GetByIdAsync(id, ct)).ToActionResult(this);

    [HttpGet("{id:guid}/download")]
    public async Task<IActionResult> Download(Guid id, CancellationToken ct)
    {
        var result = await _service.DownloadAsync(id, ct);
        return result.IsSuccess
            ? File(result.Data!.Content, result.Data.ContentType, result.Data.FileName)
            : result.ToActionResult(this);
    }

    [HttpGet("template")]
    public IActionResult DownloadTemplate()
    {
        var content = _service.GenerateTemplate();
        return File(
            content,
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            "Failing_Rubric_Template.xlsx");
    }

    [HttpPost("preview")]
    [Authorize(Roles = "Admin,Examiner,Manager")]
    [RequestSizeLimit(10_485_760)]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> Preview(IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(ApiResponse.Failure(400, "An Excel file is required.", "INVALID_FILE"));

        var result = await _service.PreviewAsync(new FormFileDocumentAdapter(file), ct);
        return result.ToActionResult(this);
    }

    [HttpPut("{id:guid}/examination")]
    [Authorize(Roles = "Admin,Examiner,Manager")]
    public async Task<IActionResult> UpdateExamination(
        Guid id,
        [FromBody] UpdateFailingRubricExaminationRequest request,
        CancellationToken ct) =>
        (await _service.UpdateExaminationAsync(id, request.ExaminationId, ct)).ToActionResult(this);

    [HttpPut("criteria/{criteriaId:guid}")]
    [Authorize(Roles = "Admin,Examiner,Manager")]
    public async Task<IActionResult> UpdateCriteria(
        Guid criteriaId,
        [FromBody] UpdateFailingCriteriaRequest request,
        CancellationToken ct) =>
        (await _service.UpdateCriteriaAsync(criteriaId, request, ct)).ToActionResult(this);

    [HttpPost]
    [Authorize(Roles = "Admin,Examiner,Manager")]
    [RequestSizeLimit(10_485_760)]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> Upload(
        IFormFile file,
        [FromForm] string? fileDescription,
        CancellationToken ct)
    {
        if (!TryGetCurrentUserId(out var userId))
            return Unauthorized(ApiResponse.Failure(401, "Cannot identify the current user.", "UNAUTHORIZED"));
        if (file is null || file.Length == 0)
            return BadRequest(ApiResponse.Failure(400, "An Excel file is required.", "INVALID_FILE"));

        var result = await _service.UploadAsync(
            new FormFileDocumentAdapter(file), fileDescription, userId, ct);
        return result.ToActionResult(this, StatusCodes.Status201Created);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Admin,Examiner,Manager")]
    [RequestSizeLimit(10_485_760)]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> Update(
        Guid id,
        IFormFile? file,
        [FromForm] string? fileDescription,
        CancellationToken ct)
    {
        var upload = file is null ? null : new FormFileDocumentAdapter(file);
        var result = await _service.UpdateAsync(id, upload, fileDescription, ct);
        return result.ToActionResult(this);
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Admin,Examiner,Manager")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) =>
        (await _service.DeleteAsync(id, ct)).ToActionResult(this);

    private bool TryGetCurrentUserId(out Guid userId)
    {
        var idText = User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? User.FindFirstValue("sub")
            ?? User.FindFirstValue("nameid");
        return Guid.TryParse(idText, out userId);
    }
}
