using System.Security.Claims;
using Application.Common;
using Application.DTOs.PaperSets;
using Application.DTOs.Questions;
using Application.Interfaces;
using Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace WebApi.Controllers;

[ApiController]
[Route("api/paper-sets")]
[Authorize(Roles = "Admin,Examiner,Manager,Monitor")]
public sealed class PaperSetsController : ControllerBase
{
    private readonly IPaperSetService _service;

    public PaperSetsController(IPaperSetService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<IActionResult> GetMetadata(
        [FromQuery] PagedRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse.Success(await _service.GetPagedAsync(request, ct)));

    [HttpGet("lecturer/{lecturerId:guid}")]
    public async Task<IActionResult> GetLecturerById(
        Guid lecturerId,
        [FromQuery] PagedRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse.Success(await _service.GetLecturerByIdAsync(lecturerId, request, ct)));

    [HttpPost("preview-questions")]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> PreviewQuestions(IFormFile question, CancellationToken ct)
    {
        if (question is null || question.Length == 0)
            return BadRequest(ApiResponse.Failure(400, "A question file is required.", "FILE_REQUIRED"));

        var upload = ToUpload(question, PaperSetFileType.Question)!;
        var result = await _service.PreviewQuestionsAsync(upload, ct);
        return result.IsSuccess
            ? Ok(ApiResponse.Success(result.Data))
            : BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));
    }

    [HttpPost("preview")]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> PreviewPaperSet(
        IFormFile question,
        IFormFile? answerRubric,
        CancellationToken ct)
    {
        if (question is null || question.Length == 0)
            return BadRequest(ApiResponse.Failure(400, "A question file is required.", "FILE_REQUIRED"));

        var questionUpload = ToUpload(question, PaperSetFileType.Question)!;
        var rubricUpload = ToUpload(answerRubric, PaperSetFileType.AnswerRubric);

        var result = await _service.PreviewPaperSetAsync(questionUpload, rubricUpload, ct);
        return result.IsSuccess
            ? Ok(ApiResponse.Success(result.Data))
            : BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));
    }

    [HttpPost("read-document")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(52_428_800)]
    public async Task<IActionResult> ReadDocument(IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(ApiResponse.Failure(400, "A non-empty document file is required.", "FILE_REQUIRED"));

        await using var content = file.OpenReadStream();
        var upload = new MaterialFileUpload
        {
            FileType = PaperSetFileType.Question,
            Content = content,
            FileName = file.FileName,
            ContentType = file.ContentType,
            Length = file.Length
        };
        var result = await _service.ReadDocumentAsync(upload, ct);
        return result.IsSuccess
            ? Ok(ApiResponse.Success(result.Data))
            : BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));
    }

    [HttpGet("{id:guid}/read-files")]
    public async Task<IActionResult> ReadFiles(Guid id, CancellationToken ct)
    {
        var result = await _service.ReadFilesAsync(id, ct);
        if (result.IsSuccess) return Ok(ApiResponse.Success(result.Data));
        return result.ErrorCode == "PAPER_SET_NOT_FOUND"
            ? NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode))
            : BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetDetail(Guid id, CancellationToken ct)
    {
        var result = await _service.GetByIdAsync(id, ct);
        return result.IsSuccess
            ? Ok(ApiResponse.Success(result.Data))
            : NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode));
    }

    [HttpGet("{id:guid}/questions")]
    public async Task<IActionResult> GetQuestions(Guid id, CancellationToken ct)
    {
        var result = await _service.GetQuestionsByPaperSetIdAsync(id, ct);
        return result.IsSuccess
            ? Ok(ApiResponse.Success(result.Data))
            : NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode));
    }

    [HttpGet("{id:guid}/content")]
    public async Task<IActionResult> GetContent(Guid id, CancellationToken ct)
    {
        var result = await _service.DownloadAsync(id, ct);
        if (!result.IsSuccess) return NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode));
        return File(result.Data!.Content, result.Data.ContentType, result.Data.FileName);
    }

    [HttpPost]
    [Authorize(Roles = "Admin,Examiner,Manager,Monitor")]
    [RequestSizeLimit(524_288_000)]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> Create(
        [FromForm] CreatePaperSetRequest request,
        CancellationToken ct)
    {
        var uploads = BuildUploads(request.Question, request.AnswerRubric, request.AnswerTemplate);
        if (!TryGetCurrentUserId(out var userId)) return Unauthorized(ApiResponse.Failure(401, "Không xác thực được danh tính người dùng.", "UNAUTHORIZED"));
        var result = await _service.CreateAsync(request.Description ?? string.Empty, request.ExaminationId, request.Questions.Select(ToQuestionInput).ToList(), uploads, userId, ct);

        if (result.IsSuccess) return Ok(ApiResponse.Success(result.Data));
        if (result.ErrorCode == "LECTURER_REQUIRED") return StatusCode(403, ApiResponse.Failure(403, result.Error!, result.ErrorCode));
        return BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));
    }

    [HttpPost("batch")]
    [Authorize(Roles = "Admin,Examiner,Manager,Monitor")]
    [RequestSizeLimit(524_288_000)]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> CreateMany(
       [FromForm] CreatePaperSetsRequest request,
       CancellationToken ct)
    {
       var materials = request.Materials
           .Select(item => new CreatePaperSetInput
           {
               Description = item.Description ?? string.Empty,
               ExaminationId = item.ExaminationId,
               Questions = item.Questions.Select(ToQuestionInput).ToList(),
               Files = BuildUploads(item.Question, item.AnswerRubric, item.AnswerTemplate)
           })
           .ToList();

        if (!TryGetCurrentUserId(out var userId)) return Unauthorized(ApiResponse.Failure(401, "Không xác thực được danh tính người dùng.", "UNAUTHORIZED"));
            var result = await _service.CreateManyAsync(materials, userId, ct);

        if (result.IsSuccess)
            return Ok(ApiResponse.Success(result.Data));
        if (result.ErrorCode == "LECTURER_REQUIRED")
            return StatusCode(403, ApiResponse.Failure(403, result.Error!, result.ErrorCode));
        return BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));
    }

    [HttpPost("{id:guid}/files")]
    [Authorize(Roles = "Admin,Examiner,Manager,Monitor")]
    [RequestSizeLimit(524_288_000)]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> AddFiles(
        Guid id,
        [FromForm] AddPaperSetFilesRequest request,
        CancellationToken ct)
    {
        var result = await _service.AddFilesAsync(
            id,
            BuildUploads(request.Question, request.AnswerRubric, request.AnswerTemplate),
            ct);

        if (result.IsSuccess) return Ok(ApiResponse.Success(result.Data));
        return result.ErrorCode == "PAPER_SET_NOT_FOUND"
            ? NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode))
            : BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Admin,Examiner,Manager,Monitor")]
    public async Task<IActionResult> Update(
        Guid id,
        [FromBody] UpdatePaperSetRequest request,
        CancellationToken ct)
    {
        var result = await _service.UpdateAsync(id, request, ct);
        return result.IsSuccess
            ? Ok(ApiResponse.Success(result.Data))
            : result.ErrorCode == "PAPER_SET_NOT_FOUND"
                ? NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode))
                : BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Admin,Examiner,Manager,Monitor")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var result = await _service.DeleteAsync(id, ct);
        return result.IsSuccess
            ? Ok(ApiResponse.Success(null))
            : result.ErrorCode == "PAPER_SET_NOT_FOUND" 
                ? NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode)) 
                : BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));
    }

    private static List<MaterialFileUpload> BuildUploads(
        IFormFile? question, IFormFile? answerRubric, IFormFile? answerTemplate) =>
        new[]
        {
            ToUpload(question, PaperSetFileType.Question),
            ToUpload(answerRubric, PaperSetFileType.AnswerRubric),
            ToUpload(answerTemplate, PaperSetFileType.AnswerTemplate)
        }
        .Where(upload => upload is not null)
        .Select(upload => upload!)
        .ToList();

    private static MaterialFileUpload? ToUpload(IFormFile? file, PaperSetFileType type) =>
        file is null
            ? null
            : new MaterialFileUpload
            {
                FileType = type,
                Content = file.OpenReadStream(),
                FileName = file.FileName,
                ContentType = file.ContentType,
                Length = file.Length
            };

    private static CreateQuestionInput ToQuestionInput(CreateQuestionRequest question) => new()
    {
        Title = question.Title,
        Content = question.Content,
        Point = question.Point
    };

    private bool TryGetCurrentUserId(out Guid userId)
    {
        var idStr = User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? User.FindFirstValue("sub")
            ?? User.FindFirstValue("nameid");
        return Guid.TryParse(idStr, out userId);
    }
}