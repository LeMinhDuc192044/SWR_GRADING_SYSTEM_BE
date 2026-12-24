using System.Security.Claims;
using Application.Common;
using Application.DTOs.Examinations;
using Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace WebApi.Controllers;

[ApiController]
[Authorize]
[Route("api/examinations/{examinationId:guid}/sessions")]
public sealed class ExaminationSessionsController : ControllerBase
{
    private readonly IExaminationSessionService _service;

    public ExaminationSessionsController(IExaminationSessionService service)
    {
        _service = service;
    }

    [HttpGet]
    [Authorize(Roles = "Admin,Examiner,Manager,Monitor")]
    public async Task<IActionResult> GetAll(Guid examinationId, CancellationToken ct)
    {
        var result = await _service.GetByExaminationAsync(examinationId, ct);
        return ResultResponse(result);
    }

    [HttpGet("{sessionId:guid}")]
    [Authorize(Roles = "Admin,Examiner,Manager,Monitor")]
    public async Task<IActionResult> GetById(Guid examinationId, Guid sessionId, CancellationToken ct)
    {
        var result = await _service.GetByIdAsync(examinationId, sessionId, ct);
        return result.IsSuccess
            ? Ok(ApiResponse.Success(result.Data))
            : NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode));
    }

    [HttpPost]
    [Authorize(Roles = "Admin,Examiner")]
    public async Task<IActionResult> Create(Guid examinationId, [FromBody] CreateExaminationSessionRequest request, CancellationToken ct)
    {
        var result = await _service.CreateAsync(examinationId, request, ct);
        return ResultResponse(result);
    }

    [HttpGet("~/api/examination-sessions")]
    [Authorize(Roles = "Admin,Examiner,Manager,Monitor")]
    public async Task<IActionResult> GetAllSessions([FromQuery] PagedRequest request, CancellationToken ct)
    {
        var result = await _service.GetPagedAsync(request, ct);
        return Ok(ApiResponse.Success(result));
    }

    [HttpGet("~/api/students/{studentId:guid}/examination-sessions")]
    [Authorize]
    public async Task<IActionResult> GetStudentSessions(Guid studentId, [FromQuery] PagedRequest request, CancellationToken ct)
    {
        var isElevated = User.IsInRole("Admin") || User.IsInRole("Examiner") || User.IsInRole("Manager") || User.IsInRole("Monitor");
        var currentUserId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!isElevated && (!Guid.TryParse(currentUserId, out var uid) || uid != studentId))
        {
            return StatusCode(StatusCodes.Status403Forbidden,
                ApiResponse.Failure(403, "Bạn không có quyền xem lịch thi của sinh viên khác.", "FORBIDDEN"));
        }

        var result = await _service.GetPagedByStudentAsync(studentId, request, ct);
        return result.IsSuccess
            ? Ok(ApiResponse.Success(result.Data))
            : NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode));
    }

    [HttpPost("~/api/examination-sessions/{examinationSessionId:guid}/students")]
    [Authorize(Roles = "Admin,Examiner")]
    public async Task<IActionResult> AssignStudents(
        Guid examinationSessionId,
        [FromBody] AssignStudentsToExaminationSessionRequest request,
        CancellationToken ct)
    {
        var result = await _service.AssignStudentsAsync(examinationSessionId, request, ct);
        return ResultResponse(result);
    }

    // How many and which students of the session have no submission yet.
    [HttpGet("~/api/examination-sessions/{examinationSessionId:guid}/missing-submissions")]
    [Authorize(Roles = "Admin,Examiner,Manager,Monitor")]
    public async Task<IActionResult> GetMissingSubmissions(Guid examinationSessionId, CancellationToken ct)
    {
        var result = await _service.GetMissingSubmissionsAsync(examinationSessionId, ct);
        return result.IsSuccess
            ? Ok(ApiResponse.Success(result.Data))
            : NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode));
    }

    // Adds the students of an Excel file (student code column) to the roster of the session.
    [HttpPost("~/api/examination-sessions/{examinationSessionId:guid}/students/import-excel")]
    [Authorize(Roles = "Admin,Examiner")]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> ImportStudentsFromExcel(
        Guid examinationSessionId, IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(ApiResponse.Failure(400, "Please select an Excel file.", "FILE_REQUIRED"));
        if (!Path.GetExtension(file.FileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            return BadRequest(ApiResponse.Failure(400, "Only .xlsx files are supported.", "INVALID_FILE_FORMAT"));
        if (file.Length > 5 * 1024 * 1024)
            return BadRequest(ApiResponse.Failure(400, "The Excel file must be between 1 byte and 5 MB.", "FILE_SIZE_LIMIT"));

        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);

        var result = await _service.ImportStudentsFromExcelAsync(examinationSessionId, buffer, ct);
        if (!result.IsSuccess)
            return result.ErrorCode == "EXAMINATION_SESSION_NOT_FOUND"
                ? NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode))
                : BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));

        // Some rows were skipped: the valid rows are saved, but the call reports HTTP 400
        // and keeps the detail of every skipped row.
        if (result.Data!.Errors.Count > 0)
            return BadRequest(ApiResponse.FailureWithData(
                result.Data,
                400,
                "Some rows could not be imported.",
                "IMPORT_COMPLETED_WITH_ERRORS"));

        return Ok(ApiResponse.Success(result.Data));
    }

    [HttpGet("~/api/examination-sessions/{examinationSessionId:guid}/results")]
    [Authorize(Roles = "Admin,Examiner,Manager,Monitor")]
    public async Task<IActionResult> GetResults(Guid examinationSessionId, CancellationToken ct)
    {
        var result = await _service.GetResultsAsync(examinationSessionId, ct);
        return result.IsSuccess
            ? Ok(ApiResponse.Success(result.Data))
            : NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode));
    }

    [HttpPut("{sessionId:guid}")]
    [Authorize(Roles = "Admin,Examiner")]
    public async Task<IActionResult> Update(Guid examinationId, Guid sessionId, [FromBody] UpdateExaminationSessionRequest request, CancellationToken ct)
    {
        var result = await _service.UpdateAsync(examinationId, sessionId, request, ct);
        return ResultResponse(result);
    }

    [HttpDelete("{sessionId:guid}")]
    [Authorize(Roles = "Admin,Examiner")]
    public async Task<IActionResult> Delete(Guid examinationId, Guid sessionId, CancellationToken ct)
    {
        var result = await _service.DeleteAsync(examinationId, sessionId, ct);
        return result.IsSuccess
            ? Ok(ApiResponse.Success(null))
            : NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode));
    }

    [HttpPost("import")]
    [Authorize(Roles = "Admin,Examiner")]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> CreateFromExcel(
        Guid examinationId, [FromForm] CreateExaminationSessionFromExcelForm form,
        [FromQuery] PagedRequest paging, CancellationToken ct)
    {
        if (!Path.GetExtension(form.File.FileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            return BadRequest(ApiResponse.Failure(400, "Only .xlsx files are supported.", "INVALID_FILE_FORMAT"));
        if (form.File.Length == 0 || form.File.Length > 5 * 1024 * 1024)
            return BadRequest(ApiResponse.Failure(400, "The Excel file must be between 1 byte and 5 MB.", "FILE_SIZE_LIMIT"));

        var request = new CreateExaminationSessionRequest
        {
            ExaminationCode = form.ExaminationCode,
            StartDate = form.StartDate,
            StartTime = form.StartTime,
            Status = form.Status,
            PaperSetId = form.PaperSetId
        };

        using var buffer = new MemoryStream();
        await form.File.CopyToAsync(buffer, ct);

        var result = await _service.CreateWithStudentExcelAsync(examinationId, request, buffer, ct, paging);
        // Some rows failed: the session is created with the valid students, but the call reports
        // the failure with HTTP 400 and keeps every successful and bad row.
        if (result.IsSuccess && result.Data!.ErrorCount > 0)
            return BadRequest(ApiResponse.FailureWithData(
                result.Data,
                400,
                "Some rows could not be imported.",
                "IMPORT_COMPLETED_WITH_ERRORS"));

        return ResultResponse(result);
    }

    [HttpPost("import/preview")]
    [Authorize(Roles = "Admin,Examiner")]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> PreviewFromExcel(
        Guid examinationId, IFormFile? file, [FromQuery] PagedRequest paging, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(ApiResponse.Failure(400, "Please select an Excel file.", "FILE_REQUIRED"));
        if (!Path.GetExtension(file.FileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            return BadRequest(ApiResponse.Failure(400, "Only .xlsx files are supported.", "INVALID_FILE_FORMAT"));
        if (file.Length > 5 * 1024 * 1024)
            return BadRequest(ApiResponse.Failure(400, "The Excel file must be between 1 byte and 5 MB.", "FILE_SIZE_LIMIT"));

        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);

        var preview = await _service.PreviewWithStudentExcelAsync(examinationId, buffer, ct, paging);
        // Some rows would fail: report the error with HTTP 400, but keep every successful and bad row.
        if (preview.IsSuccess && preview.Data!.ErrorCount > 0)
            return BadRequest(ApiResponse.FailureWithData(
                preview.Data,
                400,
                "Some rows could not be imported.",
                "IMPORT_COMPLETED_WITH_ERRORS"));

        return ResultResponse(preview);
    }

    private IActionResult ResultResponse<T>(Application.Common.Result<T> result)
    {
        if (result.IsSuccess)
            return Ok(ApiResponse.Success(result.Data));
        if (result.ErrorCode is "EXAMINATION_NOT_FOUND" or "EXAMINATION_SESSION_NOT_FOUND")
            return NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode));
        return BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));
    }
}
