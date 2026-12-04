using Application.Common;
using Application.DTOs.Semesters;

namespace Application.Interfaces;

public interface ISemesterService
{
    Task<PagedResult<SemesterDTO>> GetPagedAsync(PagedRequest request, string? sortBy = null, string? sortOrder = null, CancellationToken ct = default);
    Task<PagedResult<SemesterOverviewDTO>> GetWithExaminationsAsync(PagedRequest request, CancellationToken ct = default);
    Task<Result<SemesterDetailDTO>> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<Result<SemesterDTO>> CreateAsync(CreateSemesterRequest request, CancellationToken ct = default);
    Task<Result<SemesterDTO>> UpdateAsync(Guid id, UpdateSemesterRequest request, CancellationToken ct = default);
    Task<Result<SemesterDTO>> UpdateStatusAsync(Guid id, UpdateSemesterStatusRequest request, CancellationToken ct = default);
    Task<Result> DeleteAsync(Guid id, CancellationToken ct = default);
    Task<Result<SemesterPurgeResultDto>> PurgeAsync(Guid id, CancellationToken ct = default);
    Task<Result<StudentSemesterImportResultDto>> AddStudentsAsync(Guid semesterId, IReadOnlyList<AddStudentToSemesterRequest> requests, CancellationToken ct = default);
    Task<Result<StudentSemesterImportResultDto>> ImportStudentsFromExcelAsync(Guid semesterId, Stream fileStream, CancellationToken ct = default);
    Task<Result<StudentSemesterImportResultDto>> PreviewStudentsFromExcelAsync(Guid semesterId, Stream fileStream, CancellationToken ct = default);
    byte[] GenerateStudentImportTemplate();
}