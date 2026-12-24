using Application.Common;
using Application.DTOs.Examinations;

namespace Application.Interfaces;

public interface IExaminationSessionService
{
    Task<Result<IReadOnlyList<ExaminationSessionDTO>>> GetByExaminationAsync(Guid examinationId, CancellationToken ct = default);
    Task<Result<ExaminationSessionDTO>> GetByIdAsync(Guid examinationId, Guid sessionId, CancellationToken ct = default);
    Task<Result<ExaminationSessionDTO>> CreateAsync(Guid examinationId, CreateExaminationSessionRequest request, CancellationToken ct = default);
    Task<Result<ExaminationSessionDTO>> UpdateAsync(Guid examinationId, Guid sessionId, UpdateExaminationSessionRequest request, CancellationToken ct = default);
    Task<Result> DeleteAsync(Guid examinationId, Guid sessionId, CancellationToken ct = default);
    Task<Result<ExaminationSessionImportResultDTO>> CreateWithStudentExcelAsync(
        Guid examinationId, CreateExaminationSessionRequest request, Stream excelStream,
        CancellationToken ct = default, PagedRequest? paging = null);

    Task<Result<ExaminationSessionImportPreviewDTO>> PreviewWithStudentExcelAsync(
        Guid examinationId, Stream excelStream, CancellationToken ct = default, PagedRequest? paging = null);
    Task<PagedResult<ExaminationSessionListItemDTO>> GetPagedAsync(PagedRequest request, CancellationToken ct = default);

    Task<Result<PagedResult<StudentExaminationSessionDTO>>> GetPagedByStudentAsync(
        Guid studentId, PagedRequest request, CancellationToken ct = default);

    Task<Result<ExaminationSessionResultsDTO>> GetResultsAsync(Guid examinationSessionId, CancellationToken ct = default);

    Task<Result<ExaminationSessionStudentAssignmentResultDTO>> AssignStudentsAsync(
        Guid examinationSessionId,
        AssignStudentsToExaminationSessionRequest request,
        CancellationToken ct = default);

    Task<Result<ExaminationSessionMissingSubmissionsDTO>> GetMissingSubmissionsAsync(
        Guid examinationSessionId,
        CancellationToken ct = default);

    Task<Result<ExaminationSessionStudentImportResultDTO>> ImportStudentsFromExcelAsync(
        Guid examinationSessionId,
        Stream excelStream,
        CancellationToken ct = default);
}
