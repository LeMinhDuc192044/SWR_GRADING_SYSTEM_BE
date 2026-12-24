using Application.Common;
using Application.DTOs.Semesters;
using Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace WebApi.Controllers;

[ApiController]
[Route("api/semesters")]
public class SemestersController : ControllerBase
{
    private readonly ISemesterService _service;

    public SemestersController(ISemesterService service)
    {
        _service = service;
    }

    [HttpGet]
    [Authorize(Roles = "Admin,Examiner,Manager")]
    public async Task<IActionResult> GetAll(
        [FromQuery] PagedRequest request,
        [FromQuery] string? sortBy,
        [FromQuery] string? sortOrder,
        CancellationToken ct)
        => Ok(ApiResponse.Success(await _service.GetPagedAsync(request, sortBy, sortOrder, ct)));

    // Every semester with its examinations and, under each examination, its sessions.
    [HttpGet("with-examinations")]
    [Authorize(Roles = "Admin,Examiner,Manager")]
    public async Task<IActionResult> GetWithExaminations(
        [FromQuery] PagedRequest request,
        CancellationToken ct)
        => Ok(ApiResponse.Success(await _service.GetWithExaminationsAsync(request, ct)));

    [HttpGet("{id:guid}")]
    [Authorize(Roles = "Admin,Examiner,Manager")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        var result = await _service.GetByIdAsync(id, ct);
        return result.IsSuccess ? Ok(ApiResponse.Success(result.Data)) : NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode));
    }

    [HttpPost]
    [Authorize(Roles = "Admin,Examiner,Manager")]
    public async Task<IActionResult> Create(
        [FromBody] CreateSemesterRequest request,
        CancellationToken ct)
    {
        var result = await _service.CreateAsync(request, ct);
        if (result.IsSuccess)
            return Ok(ApiResponse.Success(result.Data));

        return result.ErrorCode == "SEMESTER_CODE_EXISTS"
            ? Conflict(ApiResponse.Failure(409, result.Error!, result.ErrorCode))
            : BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Admin,Examiner,Manager")]
    public async Task<IActionResult> Update(
        Guid id,
        [FromBody] UpdateSemesterRequest request,
        CancellationToken ct)
    {
        var result = await _service.UpdateAsync(id, request, ct);
        if (result.IsSuccess)
            return Ok(ApiResponse.Success(result.Data));
        if (result.ErrorCode == "SEMESTER_NOT_FOUND")
            return NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode));
        if (result.ErrorCode == "SEMESTER_CODE_EXISTS")
            return Conflict(ApiResponse.Failure(409, result.Error!, result.ErrorCode));
        return BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Admin,Examiner,Manager")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var result = await _service.DeleteAsync(id, ct);
        if (result.IsSuccess)
            return Ok(ApiResponse.Success(null));
        if (result.ErrorCode == "SEMESTER_NOT_FOUND")
            return NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode));
        if (result.ErrorCode == "SEMESTER_HAS_EXAMINATIONS")
            return Conflict(ApiResponse.Failure(409, result.Error!, result.ErrorCode));
        return BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));
    }

    // Deletes every examination, session, grading session, submission, application and
    // enrolment created under the semester, plus the paper sets connected to those
    // examinations and sessions and the semester itself.
    [HttpDelete("{semesterId:guid}/purge")]
    [Authorize(Roles = "Admin,Examiner,Manager")]
    public async Task<IActionResult> Purge(Guid semesterId, CancellationToken ct)
    {
        var result = await _service.PurgeAsync(semesterId, ct);
        if (result.IsSuccess)
            return Ok(ApiResponse.Success(result.Data));
        if (result.ErrorCode == "SEMESTER_NOT_FOUND")
            return NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode));
        return BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));
    }

    [HttpPatch("{id:guid}/status")]
    [Authorize(Roles = "Admin,Examiner,Manager")]
    public async Task<IActionResult> UpdateStatus(
        Guid id,
        [FromBody] UpdateSemesterStatusRequest request,
        CancellationToken ct)
    {
        var result = await _service.UpdateStatusAsync(id, request, ct);
        if (result.IsSuccess)
            return Ok(ApiResponse.Success(result.Data));
        if (result.ErrorCode == "SEMESTER_NOT_FOUND")
            return NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode));
        return BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));
    }

    [HttpPost("{id:guid}/students")]
    [Authorize(Roles = "Admin,Examiner,Manager")]
    public async Task<IActionResult> AddStudents(
        Guid id,
        [FromBody] List<AddStudentToSemesterRequest> requests,
        [FromQuery] PagedRequest paging,
        CancellationToken ct)
    {
        var result = await _service.AddStudentsAsync(id, requests, ct, paging);
        if (result.IsSuccess)
            return Ok(ApiResponse.Success(result.Data));
        if (result.ErrorCode == "SEMESTER_NOT_FOUND")
            return NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode));
        return BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));
    }

    // Students enrolled in the semester (added by hand or imported from Excel) with their monitor.
    [HttpGet("{id:guid}/students")]
    [Authorize(Roles = "Admin,Examiner,Manager")]
    public async Task<IActionResult> GetStudents(
        Guid id,
        [FromQuery] PagedRequest request,
        [FromQuery] string? search,
        CancellationToken ct)
    {
        var result = await _service.GetStudentsAsync(id, request, search, ct);
        if (result.IsSuccess)
            return Ok(ApiResponse.Success(result.Data));
        return result.ErrorCode == "SEMESTER_NOT_FOUND"
            ? NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode))
            : BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));
    }

    [HttpGet("students/import-template")]
    [Authorize(Roles = "Admin,Examiner,Manager")]
    public IActionResult DownloadStudentImportTemplate()
    {
        var content = _service.GenerateStudentImportTemplate();
        return File(
            content,
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            "Semester_Student_Import_Template.xlsx");
    }

    [HttpPost("{id:guid}/students/import-excel")]
    [Authorize(Roles = "Admin,Examiner,Manager")]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> ImportStudents(Guid id, IFormFile? file, [FromQuery] PagedRequest paging, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(ApiResponse.Failure(400, "Please select an Excel file.", "FILE_REQUIRED"));

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (extension != ".xlsx" && extension != ".xls")
            return BadRequest(ApiResponse.Failure(400, "Only .xlsx or .xls files are supported.", "INVALID_FILE_FORMAT"));

        if (file.Length > 10 * 1024 * 1024)
            return BadRequest(ApiResponse.Failure(400, "The file size must not exceed 10 MB.", "FILE_SIZE_LIMIT"));

        await using var stream = new MemoryStream();
        await file.CopyToAsync(stream, ct);
        stream.Position = 0;

        var result = await _service.ImportStudentsFromExcelAsync(id, stream, ct, paging);
        if (!result.IsSuccess)
            return result.ErrorCode == "SEMESTER_NOT_FOUND"
                ? NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode))
                : BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));

        // Some rows failed (duplicate, unknown code and so on): the valid rows are imported, but the
        // call reports the failure with HTTP 400 and keeps the detail of every bad row.
        if (result.Data!.ErrorCount > 0)
            return BadRequest(ApiResponse.FailureWithData(
                result.Data,
                400,
                "Some rows could not be imported.",
                "IMPORT_COMPLETED_WITH_ERRORS"));

        return Ok(ApiResponse.Success(result.Data));
    }

    [HttpPost("{id:guid}/students/import-excel/preview")]
    [Authorize(Roles = "Admin,Examiner,Manager")]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> PreviewImportStudents(Guid id, IFormFile? file, [FromQuery] PagedRequest paging, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(ApiResponse.Failure(400, "Please select an Excel file.", "FILE_REQUIRED"));

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (extension != ".xlsx" && extension != ".xls")
            return BadRequest(ApiResponse.Failure(400, "Only .xlsx or .xls files are supported.", "INVALID_FILE_FORMAT"));

        if (file.Length > 10 * 1024 * 1024)
            return BadRequest(ApiResponse.Failure(400, "The file size must not exceed 10 MB.", "FILE_SIZE_LIMIT"));

        await using var stream = new MemoryStream();
        await file.CopyToAsync(stream, ct);
        stream.Position = 0;

        var result = await _service.PreviewStudentsFromExcelAsync(id, stream, ct, paging);
        if (!result.IsSuccess)
            return result.ErrorCode == "SEMESTER_NOT_FOUND"
                ? NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode))
                : BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));

        // Some rows would fail: report the error with HTTP 400, but keep every successful and bad row.
        if (result.Data!.ErrorCount > 0)
            return BadRequest(ApiResponse.FailureWithData(
                result.Data,
                400,
                "Some rows could not be imported.",
                "IMPORT_COMPLETED_WITH_ERRORS"));

        return Ok(ApiResponse.Success(result.Data));
    }
}