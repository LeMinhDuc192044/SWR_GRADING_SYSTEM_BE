using Application.Common;
using Application.DTOs.Questions;
using Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace WebApi.Controllers;

[ApiController]
[Route("api/questions")]
[Authorize(Roles = "Examiner,Admin,Monitor,Manager")]
public sealed class QuestionsController : ControllerBase
{
    private readonly IPaperSetService _service;

    public QuestionsController(IPaperSetService service)
    {
        _service = service;
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        var result = await _service.GetQuestionByIdAsync(id, ct);
        return result.IsSuccess
            ? Ok(ApiResponse.Success(result.Data))
            : NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode));
    }

    /// <summary>
    /// Updates a question. The points of the whole paper set must still add up to 10 afterwards.
    /// </summary>
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(
        Guid id, [FromBody] UpdateQuestionRequest request, CancellationToken ct)
    {
        var result = await _service.UpdateQuestionAsync(id, request, ct);
        if (result.IsSuccess)
            return Ok(ApiResponse.Success(result.Data));

        return result.ErrorCode == "QUESTION_NOT_FOUND"
            ? NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode))
            : BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));
    }

    /// <summary>
    /// Replaces the criteria of a question. Their points must add up to the question's point.
    /// </summary>
    [HttpPut("{id:guid}/criteria")]
    public async Task<IActionResult> UpdateCriteria(
        Guid id, [FromBody] UpdateQuestionCriteriaRequest request, CancellationToken ct)
    {
        var result = await _service.UpdateQuestionCriteriaAsync(id, request, ct);
        if (result.IsSuccess)
            return Ok(ApiResponse.Success(result.Data));

        return result.ErrorCode == "QUESTION_NOT_FOUND"
            ? NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode))
            : BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode));
    }

    /// <summary>Assigns (or clears) the diagram used as the reference model for a question.</summary>
    [HttpPut("{questionId:guid}/diagram")]
    public async Task<IActionResult> AssignDiagram(
        Guid questionId, [FromBody] AssignQuestionDiagramRequest request, CancellationToken ct)
    {
        var result = await _service.AssignDiagramAsync(questionId, request.DiagramId, ct);
        if (result.IsSuccess)
            return Ok(ApiResponse.Success(result.Data));

        return result.ErrorCode switch
        {
            "QUESTION_NOT_FOUND" or "DIAGRAM_NOT_FOUND" =>
                NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode)),
            _ => BadRequest(ApiResponse.Failure(400, result.Error!, result.ErrorCode))
        };
    }

    [HttpGet]
    public async Task<IActionResult> GetByPaperSetId([FromQuery] Guid? paperSetId, CancellationToken ct)
    {
        if (!paperSetId.HasValue)
            return BadRequest(ApiResponse.Failure(400, "paperSetId query parameter is required.", "PARAMETER_REQUIRED"));

        var result = await _service.GetQuestionsByPaperSetIdAsync(paperSetId.Value, ct);
        return result.IsSuccess
            ? Ok(ApiResponse.Success(result.Data))
            : NotFound(ApiResponse.Failure(404, result.Error!, result.ErrorCode));
    }
}
