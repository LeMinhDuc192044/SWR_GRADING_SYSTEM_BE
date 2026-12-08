using Application.Common;
using Application.DTOs.PaperSets;
using Application.DTOs.Questions;

namespace Application.Interfaces;

public interface IPaperSetService
{
    Task<PagedResult<PaperSetMetadataDTO>> GetPagedAsync(PagedRequest request, CancellationToken ct = default);
    Task<PagedResult<PaperSetMetadataDTO>> GetLecturerByIdAsync(Guid lecturerId, PagedRequest request, CancellationToken ct = default);
    Task<Result<PaperSetMetadataDTO>> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<Result<IReadOnlyList<CreateQuestionInput>>> PreviewQuestionsAsync(MaterialFileUpload file, CancellationToken ct = default);
    Task<Result<PaperSetPreviewResultDTO>> PreviewPaperSetAsync(MaterialFileUpload questionFile, MaterialFileUpload? rubricFile, CancellationToken ct = default);
    Task<Result<PaperSetExtractedFileDTO>> ReadDocumentAsync(MaterialFileUpload file, CancellationToken ct = default);
    Task<Result<PaperSetExtractedContentsDTO>> ReadFilesAsync(Guid id, CancellationToken ct = default);
    Task<Result<IReadOnlyList<PaperSetMetadataDTO>>> CreateAsync(
        string description,
        Guid? examinationId,
        IReadOnlyList<CreateQuestionInput> questions,
        IReadOnlyList<MaterialFileUpload> files,
        Guid createdById,
        CancellationToken ct = default);
    Task<Result<IReadOnlyList<PaperSetMetadataDTO>>> CreateManyAsync(
        IReadOnlyList<CreatePaperSetInput> materials,
        Guid createdById,
        CancellationToken ct = default);
    Task<Result<PaperSetMetadataDTO>> AddFilesAsync(Guid id, IReadOnlyList<MaterialFileUpload> files, CancellationToken ct = default);
    Task<Result<PaperSetMetadataDTO>> UpdateAsync(Guid id, UpdatePaperSetRequest request, CancellationToken ct = default);
    Task<Result> DeleteAsync(Guid id, CancellationToken ct = default);
    Task<Result<StoredFileDownload>> DownloadAsync(Guid id, CancellationToken ct = default);
    Task<Result<IReadOnlyList<QuestionDTO>>> GetQuestionsByPaperSetIdAsync(Guid paperSetId, CancellationToken ct = default);
    Task<Result<QuestionDTO>> GetQuestionByIdAsync(Guid questionId, CancellationToken ct = default);
    Task<Result<QuestionDTO>> AssignDiagramAsync(Guid questionId, Guid? diagramId, CancellationToken ct = default);
    Task<Result<QuestionDTO>> UpdateQuestionAsync(Guid questionId, UpdateQuestionRequest request, CancellationToken ct = default);
    Task<Result<QuestionDTO>> UpdateQuestionCriteriaAsync(Guid questionId, UpdateQuestionCriteriaRequest request, CancellationToken ct = default);
    // Task<Result<IReadOnlyList<RubricDTO>>> GetRubricsByPaperSetIdAsync(Guid paperSetId, CancellationToken ct = default);
    // Task<Result<RubricDTO>> GetRubricByIdAsync(Guid rubricId, CancellationToken ct = default);
}

public sealed class StoredFileDownload
{
    public required Stream Content { get; init; }
    public string ContentType { get; init; } = "application/octet-stream";
    public string FileName { get; init; } = "download";
}