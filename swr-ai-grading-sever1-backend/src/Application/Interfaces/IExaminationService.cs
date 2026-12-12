using Application.Common;
using Application.DTOs.Examinations;

namespace Application.Interfaces;

public interface IExaminationService
{
    Task<PagedResult<ExaminationDTO>> GetPagedAsync(PagedRequest request, Guid? semesterId = null, CancellationToken ct = default);
    Task<Result<ExaminationDTO>> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<Result<ExaminationDTO>> CreateAsync(CreateExaminationRequest request, CancellationToken ct = default);
    Task<Result<ExaminationDTO>> UpdateAsync(Guid id, UpdateExaminationRequest request, CancellationToken ct = default);
    Task<Result<ExaminationDTO>> AddPaperSetsAsync(Guid id, AddPaperSetsToExaminationRequest request, CancellationToken ct = default);
    Task<Result<ExaminationDTO>> SetGivenFileAsync(Guid id, Guid givenFileId, CancellationToken ct = default);
    Task<Result> DeleteAsync(Guid id, CancellationToken ct = default);
}