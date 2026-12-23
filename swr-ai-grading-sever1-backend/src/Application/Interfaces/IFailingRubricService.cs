using Application.Common;
using Application.Common.Interfaces;
using Application.DTOs.FailingRubrics;

namespace Application.Interfaces;

public interface IFailingRubricService
{
    Task<PagedResult<FailingRubricDTO>> GetAllAsync(PagedRequest request, CancellationToken ct = default);
    Task<Result<FailingRubricDetailDTO>> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<Result<FailingRubricDetailDTO>> UploadAsync(
        IDocumentFile file, string? fileDescription, Guid userId, CancellationToken ct = default);
    Task<Result<FailingRubricDetailDTO>> UpdateAsync(
        Guid id, IDocumentFile? file, string? fileDescription, CancellationToken ct = default);
    Task<Result<FailingRubricDetailDTO>> UpdateExaminationAsync(
        Guid id, Guid? examinationId, CancellationToken ct = default);
    Task<Result<FailingRubricDetailDTO>> UpdateCriteriaAsync(
        Guid criteriaId, UpdateFailingCriteriaRequest request, CancellationToken ct = default);
    Task<Result<FailingRubricPreviewDTO>> PreviewAsync(IDocumentFile file, CancellationToken ct = default);
    byte[] GenerateTemplate();
    Task<Result> DeleteAsync(Guid id, CancellationToken ct = default);
    Task<Result<StoredFileDownload>> DownloadAsync(Guid id, CancellationToken ct = default);
}
