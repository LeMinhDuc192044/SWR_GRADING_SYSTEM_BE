using Application.Common;
using Application.Common.Interfaces;
using Application.DTOs.FailingRubrics;

namespace Application.Interfaces;

public interface IFailingRubricService
{
    Task<IReadOnlyList<FailingRubricDTO>> GetAllAsync(CancellationToken ct = default);
    Task<Result<FailingRubricDetailDTO>> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<Result<FailingRubricDetailDTO>> UploadAsync(
        IDocumentFile file, string? fileDescription, Guid userId, CancellationToken ct = default);
    Task<Result<FailingRubricDetailDTO>> UpdateAsync(
        Guid id, IDocumentFile? file, string? fileDescription, CancellationToken ct = default);
    Task<Result> DeleteAsync(Guid id, CancellationToken ct = default);
    Task<Result<StoredFileDownload>> DownloadAsync(Guid id, CancellationToken ct = default);
}
