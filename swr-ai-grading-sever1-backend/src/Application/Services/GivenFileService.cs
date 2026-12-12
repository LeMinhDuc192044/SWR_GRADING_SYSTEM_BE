using System.IO.Compression;
using Application.Common;
using Application.Common.Interfaces;
using Application.DTOs.GivenFiles;
using Application.Interfaces;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Application.Services;

/// <summary>
/// Answer template handed to students. Uploaded by the manager, versioned, never deleted:
/// old examinations keep pointing at the version they were created with.
/// </summary>
public class GivenFileService : IGivenFileService
{
    private const long MaxFileSize = 10 * 1024 * 1024;
    private const string DocxContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    private readonly IApplicationDbContext _db;
    private readonly ISupabaseStorage _storage;

    public GivenFileService(IApplicationDbContext db, ISupabaseStorage storage)
    {
        _db = db;
        _storage = storage;
    }

    public async Task<IReadOnlyList<GivenFileDTO>> GetAllAsync(CancellationToken ct = default) =>
        await _db.GivenFiles.AsNoTracking()
            .OrderByDescending(f => f.Version)
            .Select(f => new GivenFileDTO
            {
                GivenFileId = f.GivenFileId,
                DisplayName = f.DisplayName,
                Version = f.Version,
                IsCurrent = f.IsCurrent,
                CreatedDate = f.CreatedDate,
                UploadedById = f.UploadedById,
                UploadedByName = f.UploadedBy.FullName
            })
            .ToListAsync(ct);

    public async Task<Result<GivenFileDTO>> UploadAsync(IDocumentFile file, string? displayName, Guid userId, CancellationToken ct = default)
    {
        if (file.Length <= 0 || file.Length > MaxFileSize)
            return Result<GivenFileDTO>.Failure("The file must not be empty or larger than 10 MB.", "INVALID_FILE");

        var name = string.IsNullOrWhiteSpace(displayName)
            ? Path.GetFileNameWithoutExtension(file.FileName)
            : displayName.Trim();
        if (name.Length is 0 or > 255)
            return Result<GivenFileDTO>.Failure("Display name must be 1 to 255 characters.", "INVALID_FILE");

        using var content = new MemoryStream();
        await file.CopyToAsync(content, ct);
        if (!Path.GetExtension(file.FileName).Equals(".docx", StringComparison.OrdinalIgnoreCase) || !IsDocx(content))
            return Result<GivenFileDTO>.Failure("Only a valid .docx file is accepted.", "INVALID_FILE_TYPE");

        var uploader = await _db.Staff.FirstOrDefaultAsync(s => s.Id == userId, ct);
        if (uploader is null)
            return Result<GivenFileDTO>.Failure("Uploader not found.", "STAFF_NOT_FOUND");

        var givenFile = new GivenFile
        {
            DisplayName = name,
            Version = (await _db.GivenFiles.MaxAsync(f => (int?)f.Version, ct) ?? 0) + 1,
            IsCurrent = true,
            CreatedDate = DateTime.UtcNow,
            UploadedById = userId
        };
        givenFile.StoragePath = $"given-files/{givenFile.GivenFileId:N}.docx";

        content.Position = 0;
        await _storage.UploadAsync(givenFile.StoragePath, content, DocxContentType, ct);
        try
        {
            await ReplaceCurrentAsync(() => _db.GivenFiles.Add(givenFile), ct);
        }
        catch
        {
            try { await _storage.DeleteAsync(givenFile.StoragePath, CancellationToken.None); } catch { }
            throw;
        }

        return Result<GivenFileDTO>.Success(ToDto(givenFile, uploader.FullName));
    }

    public async Task<Result<GivenFileDTO>> SetCurrentAsync(Guid id, CancellationToken ct = default)
    {
        var givenFile = await _db.GivenFiles.Include(f => f.UploadedBy)
            .FirstOrDefaultAsync(f => f.GivenFileId == id, ct);
        if (givenFile is null)
            return Result<GivenFileDTO>.Failure("Given file not found.", "GIVEN_FILE_NOT_FOUND");

        if (!givenFile.IsCurrent)
            await ReplaceCurrentAsync(() => givenFile.IsCurrent = true, ct);

        return Result<GivenFileDTO>.Success(ToDto(givenFile, givenFile.UploadedBy.FullName));
    }

    public async Task<Result<StoredFileDownload>> DownloadAsync(Guid id, CancellationToken ct = default)
    {
        var givenFile = await _db.GivenFiles.AsNoTracking().FirstOrDefaultAsync(f => f.GivenFileId == id, ct);
        if (givenFile is null)
            return Result<StoredFileDownload>.Failure("Given file not found.", "GIVEN_FILE_NOT_FOUND");

        var fileName = givenFile.DisplayName.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)
            ? givenFile.DisplayName
            : givenFile.DisplayName + ".docx";
        return Result<StoredFileDownload>.Success(await _storage.DownloadAsync(givenFile.StoragePath, fileName, ct));
    }

    // Two saves in one transaction: the old current row must be cleared before the new one
    // is written, or the unique index on is_current rejects it.
    private async Task ReplaceCurrentAsync(Action makeCurrent, CancellationToken ct)
    {
        await using var transaction = await _db.BeginTransactionAsync(ct);
        foreach (var current in await _db.GivenFiles.Where(f => f.IsCurrent).ToListAsync(ct))
            current.IsCurrent = false;
        await _db.SaveChangesAsync(ct);

        makeCurrent();
        await _db.SaveChangesAsync(ct);
        if (transaction is not null)
            await transaction.CommitAsync(ct);
    }

    private static bool IsDocx(Stream content)
    {
        content.Position = 0;
        try
        {
            using var zip = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);
            return zip.GetEntry("word/document.xml") is not null;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static GivenFileDTO ToDto(GivenFile file, string uploaderName) => new()
    {
        GivenFileId = file.GivenFileId,
        DisplayName = file.DisplayName,
        Version = file.Version,
        IsCurrent = file.IsCurrent,
        CreatedDate = file.CreatedDate,
        UploadedById = file.UploadedById,
        UploadedByName = uploaderName
    };
}
