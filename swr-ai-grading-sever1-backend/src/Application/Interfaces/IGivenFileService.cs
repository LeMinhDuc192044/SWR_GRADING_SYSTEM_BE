using Application.Common;
using Application.Common.Interfaces;
using Application.DTOs.GivenFiles;

namespace Application.Interfaces;

public interface IGivenFileService
{
    Task<IReadOnlyList<GivenFileDTO>> GetAllAsync(CancellationToken ct = default);
    Task<Result<GivenFileDTO>> UploadAsync(IDocumentFile file, string? displayName, Guid userId, CancellationToken ct = default);
    Task<Result<GivenFileDTO>> SetCurrentAsync(Guid id, CancellationToken ct = default);
    Task<Result<StoredFileDownload>> DownloadAsync(Guid id, CancellationToken ct = default);
}
