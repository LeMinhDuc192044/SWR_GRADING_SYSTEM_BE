using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using Application.Common;
using Application.Common.Interfaces;
using Application.DTOs.GivenFiles;
using Application.Interfaces;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Application.Services;

/// <summary>
/// Answer template handed to students. Uploaded by the manager, versioned, never deleted:
/// old examinations keep pointing at the version they were created with.
/// </summary>
public class GivenFileService : IGivenFileService
{
    private const long MaxFileSize = 10 * 1024 * 1024;
    private const int MaxUploadAttempts = 3;
    private const string DocxContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    private readonly IApplicationDbContext _db;
    private readonly ISupabaseStorage _storage;

    private readonly ILogger<GivenFileService>? _logger;

    public GivenFileService(IApplicationDbContext db, ISupabaseStorage storage, ILogger<GivenFileService>? logger = null)
    {
        _db = db;
        _storage = storage;
        _logger = logger;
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
            return Result<GivenFileDTO>.Failure("File đang trống hoặc lớn hơn 10 MB.", "INVALID_FILE");

        var name = string.IsNullOrWhiteSpace(displayName)
            ? Path.GetFileNameWithoutExtension(file.FileName)
            : displayName.Trim();
        if (name.Length is 0 or > 255)
            return Result<GivenFileDTO>.Failure("Tên hiển thị phải từ 1 đến 255 ký tự.", "INVALID_FILE");

        using var content = new MemoryStream();
        await file.CopyToAsync(content, ct);
        if (!Path.GetExtension(file.FileName).Equals(".docx", StringComparison.OrdinalIgnoreCase) || !IsDocx(content))
            return Result<GivenFileDTO>.Failure("Chỉ nhận file Word .docx hợp lệ.", "INVALID_FILE_TYPE");

        var uploader = await _db.Staff.FirstOrDefaultAsync(s => s.Id == userId, ct);
        if (uploader is null)
            return Result<GivenFileDTO>.Failure("Không tìm thấy tài khoản người đăng.", "STAFF_NOT_FOUND");

        var givenFile = new GivenFile
        {
            DisplayName = name,
            IsCurrent = true,
            CreatedDate = DateTime.UtcNow,
            UploadedById = userId
        };
        givenFile.StoragePath = $"given-files/{givenFile.GivenFileId:N}.docx";

        var bytes = content.ToArray();
        var comparedWith = await CurrentIdAsync(ct);
        if (await IsSameAsCurrentAsync(bytes, ct))
            return AlreadyCurrent();

        content.Position = 0;
        try
        {
            await _storage.UploadAsync(givenFile.StoragePath, content, DocxContentType, ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger?.LogError(exception, "Could not store {Path}", givenFile.StoragePath);
            return Result<GivenFileDTO>.Failure("Không lưu được file vào kho lưu trữ, hãy thử lại sau.", "GIVEN_FILE_STORAGE_ERROR");
        }

        // The unique indexes reject a version or current flag taken by a concurrent upload; take the next one.
        for (var attempt = 1; ; attempt++)
        {
            var committing = false;
            try
            {
                givenFile.Version = (await _db.GivenFiles.MaxAsync(f => (int?)f.Version, ct) ?? 0) + 1;

                // Checked after the version is read: a version committed later collides and comes back here.
                if (await CurrentIdAsync(ct) != comparedWith && await IsSameAsCurrentAsync(bytes, ct))
                {
                    try { await _storage.DeleteAsync(givenFile.StoragePath, CancellationToken.None); } catch { }
                    return AlreadyCurrent();
                }

                await ReplaceCurrentAsync(() => _db.GivenFiles.Add(givenFile), ct, () => committing = true);
                break;
            }
            catch (Exception exception)
            {
                if (committing)
                {
                    if (await _db.GivenFiles.AsNoTracking()
                            .AnyAsync(f => f.GivenFileId == givenFile.GivenFileId, CancellationToken.None))
                        break;
                    // The commit may still become visible, so an absent row proves nothing: keep the object.
                    throw;
                }

                // Failed before the commit, so the transaction is rolled back.
                if (exception is DbUpdateException && attempt < MaxUploadAttempts)
                {
                    // Forget the rolled back state so the next attempt reads the database again.
                    foreach (var tracked in _db.GivenFiles.Local.ToList())
                        _db.GivenFiles.Entry(tracked).State = EntityState.Detached;
                    continue;
                }

                try { await _storage.DeleteAsync(givenFile.StoragePath, CancellationToken.None); } catch { }
                if (exception is DbUpdateException)
                    return Result<GivenFileDTO>.Failure("Đang có người khác tải lên, hãy thử lại.", "GIVEN_FILE_CONFLICT");
                throw;
            }
        }

        return Result<GivenFileDTO>.Success(ToDto(givenFile, uploader.FullName));
    }

    public async Task<Result<GivenFileDTO>> SetCurrentAsync(Guid id, CancellationToken ct = default)
    {
        var givenFile = await _db.GivenFiles.Include(f => f.UploadedBy)
            .FirstOrDefaultAsync(f => f.GivenFileId == id, ct);
        if (givenFile is null)
            return Result<GivenFileDTO>.Failure("Không tìm thấy given file.", "GIVEN_FILE_NOT_FOUND");

        if (!givenFile.IsCurrent)
        {
            try
            {
                await ReplaceCurrentAsync(() => givenFile.IsCurrent = true, ct);
            }
            catch (DbUpdateException)
            {
                return Result<GivenFileDTO>.Failure("Người khác vừa đổi bản hiện hành, hãy tải lại trang.", "GIVEN_FILE_CONFLICT");
            }
        }

        return Result<GivenFileDTO>.Success(ToDto(givenFile, givenFile.UploadedBy.FullName));
    }

    public async Task<Result<StoredFileDownload>> DownloadAsync(Guid id, CancellationToken ct = default)
    {
        var givenFile = await _db.GivenFiles.AsNoTracking().FirstOrDefaultAsync(f => f.GivenFileId == id, ct);
        if (givenFile is null)
            return Result<StoredFileDownload>.Failure("Không tìm thấy given file.", "GIVEN_FILE_NOT_FOUND");

        var fileName = givenFile.DisplayName.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)
            ? givenFile.DisplayName
            : givenFile.DisplayName + ".docx";
        try
        {
            return Result<StoredFileDownload>.Success(await _storage.DownloadAsync(givenFile.StoragePath, fileName, ct));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger?.LogError(exception, "Could not read {Path}", givenFile.StoragePath);
            return Result<StoredFileDownload>.Failure("Không tải được file từ kho lưu trữ.", "GIVEN_FILE_STORAGE_ERROR");
        }
    }

    private static Result<GivenFileDTO> AlreadyCurrent() => Result<GivenFileDTO>.Failure(
        "File này giống hệt bản hiện hành nên không tạo phiên bản mới.", "GIVEN_FILE_ALREADY_CURRENT");

    private Task<Guid?> CurrentIdAsync(CancellationToken ct) =>
        _db.GivenFiles.Where(f => f.IsCurrent).Select(f => (Guid?)f.GivenFileId).FirstOrDefaultAsync(ct);

    // A second upload of the very same bytes would only add an identical version.
    private async Task<bool> IsSameAsCurrentAsync(byte[] bytes, CancellationToken ct)
    {
        var current = await _db.GivenFiles.AsNoTracking().FirstOrDefaultAsync(f => f.IsCurrent, ct);
        if (current is null)
            return false;

        try
        {
            var stored = await _storage.DownloadAsync(current.StoragePath, current.DisplayName, ct);
            await using var source = stored.Content;
            using var copy = new MemoryStream();
            await source.CopyToAsync(copy, ct);
            return copy.ToArray().AsSpan().SequenceEqual(bytes);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // An unreadable old file must not block uploading a replacement.
            _logger?.LogWarning(exception, "Could not compare with {Path}", current.StoragePath);
            return false;
        }
    }

    // Two saves in one transaction: the old current row must be cleared before the new one
    // is written, or the unique index on is_current rejects it.
    private async Task ReplaceCurrentAsync(Action makeCurrent, CancellationToken ct, Action? committing = null)
    {
        await using var transaction = await _db.BeginTransactionAsync(ct);
        foreach (var current in await _db.GivenFiles.Where(f => f.IsCurrent).ToListAsync(ct))
            current.IsCurrent = false;
        await _db.SaveChangesAsync(ct);

        makeCurrent();
        await _db.SaveChangesAsync(ct);
        if (transaction is not null)
        {
            committing?.Invoke();
            await transaction.CommitAsync(ct);
        }
    }

    private static readonly XmlReaderSettings XmlSettings = new() { MaxCharactersInDocument = 50_000_000 };

    // The package relationship must point at the main part and the content types must declare it as Word.
    private static bool DeclaresWordDocument(ZipArchive zip)
    {
        const string RelationshipsType = "application/vnd.openxmlformats-package.relationships+xml";
        XNamespace relationships = "http://schemas.openxmlformats.org/package/2006/relationships";
        XNamespace types = "http://schemas.openxmlformats.org/package/2006/content-types";

        var linked = Elements(zip, "_rels/.rels", relationships + "Relationships").Any(r =>
            r.Name == relationships + "Relationship" &&
            ((string?)r.Attribute("Type"))?.EndsWith("/officeDocument") == true &&
            ((string?)r.Attribute("Target"))?.TrimStart('/') == "word/document.xml");
        if (!linked)
            return false;

        var declared = Elements(zip, "[Content_Types].xml", types + "Types");
        bool Declares(string element, string key, string value, string contentType) => declared.Any(e =>
            e.Name == types + element &&
            (string?)e.Attribute(key) == value &&
            ((string?)e.Attribute("ContentType"))?.EndsWith(contentType) == true);

        return Declares("Override", "PartName", "/word/document.xml", "wordprocessingml.document.main+xml") &&
               (Declares("Default", "Extension", "rels", RelationshipsType) ||
                Declares("Override", "PartName", "/_rels/.rels", RelationshipsType));
    }

    private static List<XElement> Elements(ZipArchive zip, string path, XName root)
    {
        var entry = zip.GetEntry(path);
        if (entry is null)
            return [];

        using var reader = XmlReader.Create(entry.Open(), XmlSettings);
        var document = XDocument.Load(reader).Root!;
        return document.Name == root ? document.Elements().ToList() : [];
    }

    private static bool IsDocx(Stream content)
    {
        content.Position = 0;
        try
        {
            using var zip = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);
            var document = zip.GetEntry("word/document.xml");
            if (document is null || !DeclaresWordDocument(zip))
                return false;

            // Streamed and capped so a small archive cannot expand without limit; DTDs stay prohibited.
            using var reader = XmlReader.Create(document.Open(), XmlSettings);
            reader.MoveToContent();
            var isWordDocument = reader.LocalName == "document" && reader.NamespaceURI.Contains("wordprocessingml");
            while (reader.Read()) { }
            return isWordDocument;
        }
        catch (Exception exception) when (exception is InvalidDataException or XmlException)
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
