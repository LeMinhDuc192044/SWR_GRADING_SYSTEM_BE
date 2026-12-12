using Application.Common;
using Application.DTOs.Examinations;
using Application.DTOs.GivenFiles;
using Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WebApi.Common;

namespace WebApi.Controllers;

[ApiController]
[Route("api/examinations")]
[Authorize(Roles = "Admin,Examiner,Manager,Monitor")]
public class ExaminationsController : ControllerBase
{
    private readonly IExaminationService _service;

    public ExaminationsController(IExaminationService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<IActionResult> GetAll(
        [FromQuery] PagedRequest request,
        [FromQuery] Guid? semesterId,
        CancellationToken ct)
        => Ok(ApiResponse.Success(await _service.GetPagedAsync(request, semesterId, ct)));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        var result = await _service.GetByIdAsync(id, ct);
        return result.IsSuccess ? Ok(ApiResponse.Success(result.Data)) : NotFound(ApiResponse.Failure(404, result.Error!));
    }

    [HttpPost]
    [Authorize(Roles = "Admin,Examiner")]
    public async Task<IActionResult> Create(
        [FromBody] CreateExaminationRequest request,
        CancellationToken ct)
    {
        var result = await _service.CreateAsync(request, ct);
        if (result.IsSuccess)
            return Ok(ApiResponse.Success(result.Data));
        if (result.ErrorCode is "SEMESTER_NOT_FOUND" or "PAPER_SET_NOT_FOUND" or "PAPER_SET_SEMESTER_MISMATCH")
            return NotFound(ApiResponse.Failure(404, result.Error!));
        return BadRequest(ApiResponse.Failure(400, result.Error!));
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Admin,Examiner")]
    public async Task<IActionResult> Update(
        Guid id,
        [FromBody] UpdateExaminationRequest request,
        CancellationToken ct)
    {
        var result = await _service.UpdateAsync(id, request, ct);
        if (result.IsSuccess)
            return Ok(ApiResponse.Success(result.Data));
        if (result.ErrorCode is "EXAMINATION_NOT_FOUND" or "SEMESTER_NOT_FOUND" or "PAPER_SET_NOT_FOUND" or "PAPER_SET_SEMESTER_MISMATCH")
            return NotFound(ApiResponse.Failure(404, result.Error!));
        return BadRequest(ApiResponse.Failure(400, result.Error!));
    }

    [HttpPost("{id:guid}/paper-sets")]
    [Authorize(Roles = "Admin,Examiner,Monitor")]
    public async Task<IActionResult> AddPaperSets(
        Guid id,
        [FromBody] AddPaperSetsToExaminationRequest request,
        CancellationToken ct)
    {
        var result = await _service.AddPaperSetsAsync(id, request, ct);
        if (result.IsSuccess)
            return Ok(ApiResponse.Success(result.Data));
        if (result.ErrorCode == "EXAMINATION_NOT_FOUND")
            return NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode));
        if (result.ErrorCode is "PAPER_SET_NOT_FOUND" or "PAPER_SET_SEMESTER_MISMATCH")
            return NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode));
        return BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));
    }

    [HttpPut("{id:guid}/given-file")]
    [Authorize(Roles = "Admin,Manager")]
    public async Task<IActionResult> SetGivenFile(
        Guid id,
        [FromBody] SetExaminationGivenFileRequest request,
        CancellationToken ct)
        => (await _service.SetGivenFileAsync(id, request.GivenFileId, ct)).ToActionResult(this);

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Admin,Examiner")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var result = await _service.DeleteAsync(id, ct);
        if (result.IsSuccess)
            return Ok(ApiResponse.Success(null));
        if (result.ErrorCode == "EXAMINATION_NOT_FOUND")
            return NotFound(ApiResponse.Failure(404, result.Error!));
        if (result.ErrorCode == "EXAMINATION_HAS_MATERIALS")
            return Conflict(ApiResponse.Failure(409, result.Error!));
        return BadRequest(ApiResponse.Failure(400, result.Error!));
    }
}