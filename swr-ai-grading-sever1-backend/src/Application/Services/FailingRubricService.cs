using Application.Common;
using Application.Common.Interfaces;
using Application.DTOs.FailingRubrics;
using Application.Interfaces;
using ClosedXML.Excel;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Application.Services;

/// <summary>
/// Failing rubric Excel uploads. Every upload stores the file and creates one FailingCriteria row
/// for each criteria line in the workbook, all linked to the uploaded FailingRubric.
/// </summary>
public sealed class FailingRubricService : IFailingRubricService
{
    private const long MaxFileSize = 10 * 1024 * 1024;
    private const string ExcelContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private readonly IApplicationDbContext _db;
    private readonly ISupabaseStorage _storage;
    private readonly IFailingRubricExcelParser _parser;
    private readonly ILogger<FailingRubricService>? _logger;

    public FailingRubricService(
        IApplicationDbContext db,
        ISupabaseStorage storage,
        IFailingRubricExcelParser parser,
        ILogger<FailingRubricService>? logger = null)
    {
        _db = db;
        _storage = storage;
        _parser = parser;
        _logger = logger;
    }

    public async Task<PagedResult<FailingRubricDTO>> GetAllAsync(
        PagedRequest request, CancellationToken ct = default)
    {
        var query = _db.FailingRubrics.AsNoTracking()
            .OrderByDescending(rubric => rubric.Version)
            .ThenByDescending(rubric => rubric.CreatedDate);

        var totalCount = await query.CountAsync(ct);
        var items = await query
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .Select(rubric => new FailingRubricDTO
            {
                FailingRubricId = rubric.FailingRubricId,
                FileName = rubric.FileName,
                FileDescription = rubric.FileDescription,
                Version = rubric.Version,
                IsCurrent = rubric.IsCurrent,
                CreatedDate = rubric.CreatedDate,
                UploadedById = rubric.UploadedById,
                UploadedByName = rubric.UploadedBy.FullName,
                ExaminationId = rubric.ExaminationId,
                CriteriaCount = rubric.FailingCriteria.Count,
                Criteria = rubric.FailingCriteria
                    .OrderBy(criterion => criterion.Code)
                    .Select(criterion => new FailingCriteriaDTO
                    {
                        FailingCriteriaId = criterion.FailingCriteriaId,
                        Code = criterion.Code,
                        Area = criterion.Area,
                        FailingDescription = criterion.FailingDescription,
                        Consequence = criterion.Consequence,
                        CreatedDate = criterion.CreatedDate
                    })
                    .ToList()
            })
            .ToListAsync(ct);

        return new PagedResult<FailingRubricDTO>
        {
            Items = items,
            TotalCount = totalCount,
            Page = request.Page,
            PageSize = request.PageSize
        };
    }

    public async Task<Result<FailingRubricDetailDTO>> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        var rubric = await _db.FailingRubrics.AsNoTracking()
            .Include(item => item.UploadedBy)
            .Include(item => item.FailingCriteria)
            .FirstOrDefaultAsync(item => item.FailingRubricId == id, ct);
        if (rubric is null)
            return Result<FailingRubricDetailDTO>.Failure("Failing rubric not found.", "FAILING_RUBRIC_NOT_FOUND");

        return Result<FailingRubricDetailDTO>.Success(ToDetail(rubric, rubric.UploadedBy?.FullName ?? string.Empty));
    }

    public async Task<Result<FailingRubricDetailDTO>> UploadAsync(
        IDocumentFile file, string? fileDescription, Guid userId, CancellationToken ct = default)
    {
        var preparedResult = await PrepareAsync(file, ct);
        if (!preparedResult.IsSuccess)
            return Result<FailingRubricDetailDTO>.Failure(preparedResult.Error!, preparedResult.ErrorCode);
        var prepared = preparedResult.Data!;

        var uploader = await _db.Staff.FirstOrDefaultAsync(staff => staff.Id == userId, ct);
        if (uploader is null)
            return Result<FailingRubricDetailDTO>.Failure("Uploader account not found.", "STAFF_NOT_FOUND");

        var now = VietnamTime.Now;
        var rubric = new FailingRubric
        {
            FileName = NormalizeFileName(file.FileName),
            FileDescription = NormalizeDescription(fileDescription),
            CreatedDate = now,
            Version = (await _db.FailingRubrics.MaxAsync(item => (int?)item.Version, ct) ?? 0) + 1,
            IsCurrent = true,
            UploadedById = userId
        };
        rubric.FileUrl = $"failing-rubrics/{rubric.FailingRubricId:N}/{Guid.NewGuid():N}.xlsx";

        var criteria = prepared.Rows.Select(row => new FailingCriteria
        {
            FailingRubricId = rubric.FailingRubricId,
            Code = row.Code,
            Area = row.Area,
            FailingDescription = row.FailingDescription,
            Consequence = row.Consequence,
            CreatedDate = now
        }).ToList();

        if (!await TryStoreAsync(rubric.FileUrl, prepared.Content, ct))
            return Result<FailingRubricDetailDTO>.Failure(
                "Could not store the failing rubric file, try again later.", "FAILING_RUBRIC_STORAGE_ERROR");

        try
        {
            foreach (var current in await _db.FailingRubrics.Where(item => item.IsCurrent).ToListAsync(ct))
                current.IsCurrent = false;

            _db.FailingRubrics.Add(rubric);
            _db.FailingCriteria.AddRange(criteria);
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception)
        {
            _logger?.LogError(exception, "Could not save failing rubric {Id}", rubric.FailingRubricId);
            await TryDeleteAsync(rubric.FileUrl);
            return Result<FailingRubricDetailDTO>.Failure(
                "Could not save the failing rubric, try again later.", "FAILING_RUBRIC_SAVE_ERROR");
        }

        rubric.UploadedBy = uploader;
        rubric.FailingCriteria = criteria;
        return Result<FailingRubricDetailDTO>.Success(ToDetail(rubric, uploader.FullName));
    }

    public async Task<Result<FailingRubricDetailDTO>> UpdateAsync(
        Guid id, IDocumentFile? file, string? fileDescription, CancellationToken ct = default)
    {
        var rubric = await _db.FailingRubrics
            .Include(item => item.UploadedBy)
            .Include(item => item.FailingCriteria)
            .FirstOrDefaultAsync(item => item.FailingRubricId == id, ct);
        if (rubric is null)
            return Result<FailingRubricDetailDTO>.Failure("Failing rubric not found.", "FAILING_RUBRIC_NOT_FOUND");

        if (file is null && fileDescription is null)
            return Result<FailingRubricDetailDTO>.Failure(
                "Provide a file or a description to update.", "NO_CHANGES");

        PreparedFile? prepared = null;
        if (file is not null)
        {
            var preparedResult = await PrepareAsync(file, ct);
            if (!preparedResult.IsSuccess)
                return Result<FailingRubricDetailDTO>.Failure(preparedResult.Error!, preparedResult.ErrorCode);
            prepared = preparedResult.Data;
        }

        string? newPath = null;
        if (prepared is not null)
        {
            newPath = $"failing-rubrics/{rubric.FailingRubricId:N}/{Guid.NewGuid():N}.xlsx";
            if (!await TryStoreAsync(newPath, prepared.Content, ct))
                return Result<FailingRubricDetailDTO>.Failure(
                    "Could not store the failing rubric file, try again later.", "FAILING_RUBRIC_STORAGE_ERROR");
        }

        var oldPath = rubric.FileUrl;
        if (fileDescription is not null)
            rubric.FileDescription = NormalizeDescription(fileDescription);

        if (prepared is not null)
        {
            rubric.FileName = NormalizeFileName(file!.FileName);
            rubric.FileUrl = newPath!;
            rubric.Version += 1;
            rubric.IsCurrent = true;

            foreach (var other in await _db.FailingRubrics
                         .Where(item => item.IsCurrent && item.FailingRubricId != rubric.FailingRubricId)
                         .ToListAsync(ct))
                other.IsCurrent = false;

            var now = VietnamTime.Now;
            var criteria = prepared.Rows.Select(row => new FailingCriteria
            {
                FailingRubricId = rubric.FailingRubricId,
                Code = row.Code,
                Area = row.Area,
                FailingDescription = row.FailingDescription,
                Consequence = row.Consequence,
                CreatedDate = now
            }).ToList();

            _db.FailingCriteria.RemoveRange(rubric.FailingCriteria.ToList());
            rubric.FailingCriteria.Clear();
            _db.FailingCriteria.AddRange(criteria);
        }

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception)
        {
            _logger?.LogError(exception, "Could not update failing rubric {Id}", rubric.FailingRubricId);
            if (newPath is not null)
                await TryDeleteAsync(newPath);
            return Result<FailingRubricDetailDTO>.Failure(
                "Could not save the failing rubric, try again later.", "FAILING_RUBRIC_SAVE_ERROR");
        }

        if (newPath is not null && !string.Equals(oldPath, newPath, StringComparison.Ordinal))
            await TryDeleteAsync(oldPath);

        return Result<FailingRubricDetailDTO>.Success(
            ToDetail(rubric, rubric.UploadedBy?.FullName ?? string.Empty));
    }

    public async Task<Result<FailingRubricDetailDTO>> UpdateExaminationAsync(
        Guid id, Guid? examinationId, CancellationToken ct = default)
    {
        var rubric = await _db.FailingRubrics
            .Include(item => item.UploadedBy)
            .Include(item => item.FailingCriteria)
            .FirstOrDefaultAsync(item => item.FailingRubricId == id, ct);
        if (rubric is null)
            return Result<FailingRubricDetailDTO>.Failure("Failing rubric not found.", "FAILING_RUBRIC_NOT_FOUND");

        if (examinationId.HasValue)
        {
            var exists = await _db.Examinations.AsNoTracking()
                .AnyAsync(item => item.ExaminationId == examinationId.Value, ct);
            if (!exists)
                return Result<FailingRubricDetailDTO>.Failure("Examination not found.", "EXAMINATION_NOT_FOUND");
        }

        rubric.ExaminationId = examinationId;
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception)
        {
            _logger?.LogError(exception, "Could not update examination of failing rubric {Id}", rubric.FailingRubricId);
            return Result<FailingRubricDetailDTO>.Failure(
                "Could not save the failing rubric, try again later.", "FAILING_RUBRIC_SAVE_ERROR");
        }

        return Result<FailingRubricDetailDTO>.Success(
            ToDetail(rubric, rubric.UploadedBy?.FullName ?? string.Empty));
    }

    public async Task<Result<FailingRubricDetailDTO>> UpdateCriteriaAsync(
        Guid criteriaId, UpdateFailingCriteriaRequest request, CancellationToken ct = default)
    {
        var criterion = await _db.FailingCriteria
            .Include(item => item.FailingRubric)
            .ThenInclude(rubric => rubric.UploadedBy)
            .FirstOrDefaultAsync(item => item.FailingCriteriaId == criteriaId, ct);
        if (criterion is null)
            return Result<FailingRubricDetailDTO>.Failure("Failing criteria not found.", "FAILING_CRITERIA_NOT_FOUND");

        var rubric = criterion.FailingRubric;

        var code = request.Code?.Trim() ?? string.Empty;
        var area = request.Area?.Trim() ?? string.Empty;
        var description = request.FailingDescription?.Trim() ?? string.Empty;
        var consequence = request.Consequence?.Trim() ?? string.Empty;

        if (code.Length == 0 || area.Length == 0 || description.Length == 0 || consequence.Length == 0)
            return Result<FailingRubricDetailDTO>.Failure(
                "Code, area, failing description and consequence are required.", "INVALID_FAILING_CRITERIA");
        if (code.Length > 50)
            return Result<FailingRubricDetailDTO>.Failure(
                "Code must be 50 characters or fewer.", "INVALID_FAILING_CRITERIA");
        if (area.Length > 255)
            return Result<FailingRubricDetailDTO>.Failure(
                "Area must be 255 characters or fewer.", "INVALID_FAILING_CRITERIA");

        criterion.Code = code;
        criterion.Area = area;
        criterion.FailingDescription = description;
        criterion.Consequence = consequence;

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception)
        {
            _logger?.LogError(exception, "Could not update failing criteria {CriteriaId}", criterion.FailingCriteriaId);
            return Result<FailingRubricDetailDTO>.Failure(
                "Could not save the failing criteria, try again later.", "FAILING_RUBRIC_SAVE_ERROR");
        }

        await _db.FailingCriteria
            .Where(item => item.FailingRubricId == rubric.FailingRubricId && item.FailingCriteriaId != criterion.FailingCriteriaId)
            .LoadAsync(ct);
        return Result<FailingRubricDetailDTO>.Success(
            ToDetail(rubric, rubric.UploadedBy?.FullName ?? string.Empty));
    }

    public async Task<Result<FailingRubricPreviewDTO>> PreviewAsync(
        IDocumentFile file, CancellationToken ct = default)
    {
        var preparedResult = await PrepareAsync(file, ct);
        if (!preparedResult.IsSuccess)
            return Result<FailingRubricPreviewDTO>.Failure(preparedResult.Error!, preparedResult.ErrorCode);

        var rows = preparedResult.Data!.Rows;
        return Result<FailingRubricPreviewDTO>.Success(new FailingRubricPreviewDTO
        {
            FileName = NormalizeFileName(file.FileName),
            Criteria = rows.Select(row => new FailingCriteriaDTO
            {
                Code = row.Code,
                Area = row.Area,
                FailingDescription = row.FailingDescription,
                Consequence = row.Consequence
            }).ToList()
        });
    }

    public byte[] GenerateTemplate()
    {
        using var workbook = new XLWorkbook();
        var worksheet = workbook.Worksheets.Add("Failing Criteria");

        worksheet.Cell(1, 1).Value = "ID";
        worksheet.Cell(1, 2).Value = "Area";
        worksheet.Cell(1, 3).Value = "Failing condition";
        worksheet.Cell(1, 4).Value = "Result";

        var headerRange = worksheet.Range(1, 1, 1, 4);
        headerRange.Style.Font.Bold = true;
        headerRange.Style.Fill.BackgroundColor = XLColor.FromArgb(220, 230, 241);
        headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

        worksheet.Cell(2, 1).Value = "FC-01";
        worksheet.Cell(2, 2).Value = "Q1 - Cover page";
        worksheet.Cell(2, 3).Value = "Missing project name.";
        worksheet.Cell(2, 4).Value = "Fail Q1";

        worksheet.Columns().AdjustToContents();

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var rubric = await _db.FailingRubrics
            .Include(item => item.FailingCriteria)
            .FirstOrDefaultAsync(item => item.FailingRubricId == id, ct);
        if (rubric is null)
            return Result.Failure("Failing rubric not found.", "FAILING_RUBRIC_NOT_FOUND");

        var path = rubric.FileUrl;
        _db.FailingCriteria.RemoveRange(rubric.FailingCriteria);
        _db.FailingRubrics.Remove(rubric);
        await _db.SaveChangesAsync(ct);
        await TryDeleteAsync(path);
        return Result.Success();
    }

    public async Task<Result<StoredFileDownload>> DownloadAsync(Guid id, CancellationToken ct = default)
    {
        var rubric = await _db.FailingRubrics.AsNoTracking()
            .FirstOrDefaultAsync(item => item.FailingRubricId == id, ct);
        if (rubric is null)
            return Result<StoredFileDownload>.Failure("Failing rubric not found.", "FAILING_RUBRIC_NOT_FOUND");

        try
        {
            var download = await _storage.DownloadAsync(rubric.FileUrl, rubric.FileName, ct);
            return Result<StoredFileDownload>.Success(download);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger?.LogError(exception, "Could not read {Path}", rubric.FileUrl);
            return Result<StoredFileDownload>.Failure(
                "Could not read the failing rubric file.", "FAILING_RUBRIC_STORAGE_ERROR");
        }
    }

    private async Task<Result<PreparedFile>> PrepareAsync(IDocumentFile? file, CancellationToken ct)
    {
        if (file is null || file.Length <= 0)
            return Result<PreparedFile>.Failure("An Excel file is required.", "INVALID_FILE");
        if (file.Length > MaxFileSize)
            return Result<PreparedFile>.Failure("The file must not be larger than 10 MB.", "INVALID_FILE");
        if (!string.Equals(Path.GetExtension(file.FileName), ".xlsx", StringComparison.OrdinalIgnoreCase))
            return Result<PreparedFile>.Failure("Only Excel .xlsx files are accepted.", "INVALID_FILE_TYPE");

        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);
        var bytes = buffer.ToArray();
        if (bytes.Length == 0)
            return Result<PreparedFile>.Failure("An Excel file is required.", "INVALID_FILE");

        try
        {
            using var stream = new MemoryStream(bytes);
            var rows = _parser.Read(stream);
            return Result<PreparedFile>.Success(new PreparedFile(bytes, rows));
        }
        catch (InvalidDataException exception)
        {
            return Result<PreparedFile>.Failure(exception.Message, "INVALID_EXCEL_FILE");
        }
    }

    private async Task<bool> TryStoreAsync(string path, byte[] content, CancellationToken ct)
    {
        try
        {
            await using var stream = new MemoryStream(content);
            await _storage.UploadAsync(path, stream, ExcelContentType, ct);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger?.LogError(exception, "Could not store {Path}", path);
            return false;
        }
    }

    private async Task TryDeleteAsync(string path)
    {
        try
        {
            await _storage.DeleteAsync(path, CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger?.LogWarning(exception, "Could not delete {Path}", path);
        }
    }

    private static string? NormalizeDescription(string? description) =>
        string.IsNullOrWhiteSpace(description) ? null : description.Trim();

    private static string NormalizeFileName(string? fileName)
    {
        var name = Path.GetFileName(fileName ?? string.Empty).Trim();
        if (name.Length == 0) name = "failing-rubric.xlsx";
        return name.Length > 255 ? name[..255] : name;
    }

    private static FailingRubricDetailDTO ToDetail(FailingRubric rubric, string uploadedByName) => new()
    {
        FailingRubricId = rubric.FailingRubricId,
        FileName = rubric.FileName,
        FileDescription = rubric.FileDescription,
        Version = rubric.Version,
        IsCurrent = rubric.IsCurrent,
        CreatedDate = rubric.CreatedDate,
        UploadedById = rubric.UploadedById,
        UploadedByName = uploadedByName,
        ExaminationId = rubric.ExaminationId,
        CriteriaCount = rubric.FailingCriteria.Count,
        Criteria = rubric.FailingCriteria
            .OrderBy(criterion => criterion.Code)
            .Select(criterion => new FailingCriteriaDTO
            {
                FailingCriteriaId = criterion.FailingCriteriaId,
                Code = criterion.Code,
                Area = criterion.Area,
                FailingDescription = criterion.FailingDescription,
                Consequence = criterion.Consequence,
                CreatedDate = criterion.CreatedDate
            })
            .ToList()
    };

    private sealed record PreparedFile(byte[] Content, IReadOnlyList<FailingCriteriaRow> Rows);
}
