using Application.Common;
using Application.Common.Interfaces;
using Application.DTOs.Examinations;
using Microsoft.EntityFrameworkCore;
using Application.DTOs.Questions;
using Application.Interfaces;
using Domain.Entities;
using Domain.Enums;

namespace Application.Services;

public class ExaminationService : IExaminationService
{
    private const string DefaultCourseCode = "SWR302";
    private readonly IExaminationRepository _repository;
    private readonly ISemesterRepository _semesterRepository;
    private readonly IPaperSetRepository _paperSetRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IApplicationDbContext _db;


    public ExaminationService(
        IExaminationRepository repository,
        ISemesterRepository semesterRepository,
        IPaperSetRepository paperSetRepository,
        IUnitOfWork unitOfWork,
        IApplicationDbContext db)
    {
        _repository = repository;
        _semesterRepository = semesterRepository;
        _paperSetRepository = paperSetRepository;
        _unitOfWork = unitOfWork;
        _db = db;
    }

    public async Task<PagedResult<ExaminationDTO>> GetPagedAsync(
        PagedRequest request,
        Guid? semesterId = null,
        CancellationToken ct = default)
    {
        var examinations = await _repository.GetAllAsync(ct);

        IEnumerable<Examination> query = examinations;
        if (semesterId.HasValue)
            query = query.Where(e => e.SemesterId == semesterId.Value);

        var filteredExaminations = query
            .OrderByDescending(e => e.StartDate)
            .ToList();

        var pagedExaminations = filteredExaminations
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToList();

        var items = new List<ExaminationDTO>();

        // Execute database operations sequentially.
        foreach (var examination in pagedExaminations)
        {
            var dto = await ToDtoAsync(examination);
            items.Add(dto);
        }

        return new PagedResult<ExaminationDTO>
        {
            Items = items,
            TotalCount = filteredExaminations.Count,
            Page = request.Page,
            PageSize = request.PageSize
        };
    }

    public async Task<Result<ExaminationDTO>> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        var examination = await _repository.GetByIdAsync(id, ct);
        if (examination is null)
            return Result<ExaminationDTO>.Failure("Examination not found.", "EXAMINATION_NOT_FOUND");

        ExaminationDTO? dto = await ToDtoAsync(examination);
        dto.PaperSets = await LoadPaperSetsAsync(examination.ExaminationId, ct);
        return Result<ExaminationDTO>.Success(dto);
    }

    public async Task<Result<ExaminationDTO>> CreateAsync(CreateExaminationRequest request, CancellationToken ct = default)
    {
        var validation = Validate(request.Name, request.ExaminationType);
        if (validation is not null)
            return Result<ExaminationDTO>.Failure(validation, "INVALID_EXAMINATION");

        var semester = await _semesterRepository.GetByIdAsync(request.SemesterId, ct);
        if (semester is null)
            return Result<ExaminationDTO>.Failure("Semester not found.", "SEMESTER_NOT_FOUND");

        // A closed semester is finished, so no new examination may be created in it.
        if (semester.Status == SemesterStatus.Closed)
            return Result<ExaminationDTO>.Failure("Cannot create an examination in a closed semester.", "SEMESTER_CLOSED");

        var requestedPaperSetIds = GetRequestedPaperSetIds(request.PaperSetIds, null);

        var materials = new List<PaperSet>();
        foreach (var paperSetId in requestedPaperSetIds)
        {
            var material = await _paperSetRepository.GetByIdAsync(paperSetId, ct);
            var materialValidation = ValidateMaterial(material, request.SemesterId);
            if (materialValidation is not null)
                return Result<ExaminationDTO>.Failure(materialValidation.Value.Message, materialValidation.Value.Code);
            materials.Add(material!);
        }

        var endDate = request.EndDate == default ? request.StartDate : request.EndDate;
        if (endDate < request.StartDate)
            return Result<ExaminationDTO>.Failure("Examination end date must be on or after start date.", "INVALID_EXAMINATION");

        if (request.StartDate < semester.StartDate || endDate > semester.EndDate)
            return Result<ExaminationDTO>.Failure(
                $"Examination dates must be within the semester ({semester.StartDate:yyyy-MM-dd} to {semester.EndDate:yyyy-MM-dd}).",
                "EXAMINATION_DATE_OUT_OF_SEMESTER");

        var now = VietnamTime.Now;
        var examination = new Examination
        {
            Name = request.Name.Trim(),
            ExaminationType = request.ExaminationType,
            StartDate = request.StartDate,
            EndDate = endDate,
            CreatedDay = now,
            UpdatedDay = now,
            Status = request.Status,
            SemesterId = request.SemesterId,
            GivenFileId = await _db.GivenFiles.Where(f => f.IsCurrent)
                .Select(f => (Guid?)f.GivenFileId)
                .FirstOrDefaultAsync(ct)
        };

        foreach (var material in materials)
        {
            material.ExaminationId = examination.ExaminationId;
            material.Status = PaperSetStatus.Used;
            material.UpdatedDate = VietnamTime.Now;
            _paperSetRepository.Update(material);
        }

        await _repository.AddAsync(examination, ct);
        await _unitOfWork.SaveChangesAsync(ct);
        return Result<ExaminationDTO>.Success(await ToDtoAsync(examination));
    }

    public async Task<Result<ExaminationDTO>> UpdateAsync(Guid id, UpdateExaminationRequest request, CancellationToken ct = default)
    {
        var examination = await _repository.GetByIdAsync(id, ct);
        if (examination is null)
            return Result<ExaminationDTO>.Failure("Examination not found.", "EXAMINATION_NOT_FOUND");

        var name = request.Name?.Trim() ?? examination.Name;
        var type = request.ExaminationType ?? examination.ExaminationType;
 

        var semesterId = request.SemesterId ?? examination.SemesterId;
        var semester = await _semesterRepository.GetByIdAsync(semesterId, ct);
        if (semester is null)
            return Result<ExaminationDTO>.Failure("Semester not found.", "SEMESTER_NOT_FOUND");

        var startDate = request.StartDate ?? examination.StartDate;
        var endDate = request.EndDate ?? (examination.EndDate == default ? startDate : examination.EndDate);
        if (startDate >= endDate)
            return Result<ExaminationDTO>.Failure("Examination start date must be before end date.", "INVALID_EXAMINATION");

        if (startDate < semester.StartDate || endDate > semester.EndDate)
            return Result<ExaminationDTO>.Failure(
                $"Examination dates must be within the semester ({semester.StartDate:yyyy-MM-dd} to {semester.EndDate:yyyy-MM-dd}).",
                "EXAMINATION_DATE_OUT_OF_SEMESTER");

        var linkedMaterials = await _paperSetRepository.FindAsync(
            material => material.ExaminationId == examination.ExaminationId && !material.IsDeleted,
            ct);

        var requestedPaperSetIds = request.PaperSetIds is not null || request.PaperSetId.HasValue
            ? GetRequestedPaperSetIds(request.PaperSetIds, request.PaperSetId)
            : null;

        if (requestedPaperSetIds is not null)
        {
            if (requestedPaperSetIds.Count == 0)
                return Result<ExaminationDTO>.Failure("At least one paper set is required.", "PAPER_SET_NOT_FOUND");
            var selectedMaterials = new List<PaperSet>();
            foreach (var paperSetId in requestedPaperSetIds)
            {
                var material = await _paperSetRepository.GetByIdAsync(paperSetId, ct);
                var materialValidation = ValidateMaterial(material, semesterId);
                if (materialValidation is not null)
                    return Result<ExaminationDTO>.Failure(materialValidation.Value.Message, materialValidation.Value.Code);
                selectedMaterials.Add(material!);
            }

            var selectedIds = selectedMaterials.Select(material => material.PaperSetId).ToHashSet();
            foreach (var linkedMaterial in linkedMaterials.Where(linked => !selectedIds.Contains(linked.PaperSetId)))
            {
                linkedMaterial.ExaminationId = null;
                linkedMaterial.Status = PaperSetStatus.Ready;
                linkedMaterial.UpdatedDate = VietnamTime.Now;
                _paperSetRepository.Update(linkedMaterial);
            }

            foreach (var material in selectedMaterials)
            {
                material.ExaminationId = examination.ExaminationId;
                material.Status = PaperSetStatus.Used;
                material.UpdatedDate = VietnamTime.Now;
                _paperSetRepository.Update(material);
            }
        }

        examination.Name = name;
        examination.ExaminationType = type;
        examination.StartDate = startDate;
        examination.EndDate = endDate;

        examination.UpdatedDay = VietnamTime.Now;
        if (request.Status.HasValue)
        {
            if (!Enum.IsDefined(request.Status.Value))
                return Result<ExaminationDTO>.Failure("Invalid examination status.", "INVALID_EXAMINATION_STATUS");

            if (!StatusTransition.IsForward(examination.Status, request.Status.Value))
                return Result<ExaminationDTO>.Failure(
                    StatusTransition.BuildErrorMessage("examination", examination.Status, request.Status.Value),
                    "INVALID_STATUS_TRANSITION");

            examination.Status = request.Status.Value;
        }
        examination.SemesterId = semesterId;

        // No Update(): the entity is tracked, and rewriting every column would undo a given file set meanwhile.
        await _unitOfWork.SaveChangesAsync(ct);
        return Result<ExaminationDTO>.Success(await ToDtoAsync(examination));
    }

    public async Task<Result<ExaminationDTO>> AddPaperSetsAsync(Guid id, AddPaperSetsToExaminationRequest request, CancellationToken ct = default)
    {
        var examination = await _repository.GetByIdAsync(id, ct);
        if (examination is null)
            return Result<ExaminationDTO>.Failure("Examination not found.", "EXAMINATION_NOT_FOUND");

        var requestedPaperSetIds = GetRequestedPaperSetIds(request.PaperSetIds, null);
        if (requestedPaperSetIds.Count == 0)
            return Result<ExaminationDTO>.Failure("At least one paper set is required.", "PAPER_SET_NOT_FOUND");

        foreach (var paperSetId in requestedPaperSetIds)
        {
            var paperSet = await _paperSetRepository.GetByIdAsync(paperSetId, ct);
            var validation = ValidateMaterial(paperSet, examination.SemesterId);
            if (validation is not null)
                return Result<ExaminationDTO>.Failure(validation.Value.Message, validation.Value.Code);

            if (paperSet!.ExaminationId != examination.ExaminationId)
            {
                paperSet.ExaminationId = examination.ExaminationId;
                paperSet.Status = PaperSetStatus.Used;
                paperSet.UpdatedDate = VietnamTime.Now;
                _paperSetRepository.Update(paperSet);
            }
        }

        examination.UpdatedDay = VietnamTime.Now;
        await _unitOfWork.SaveChangesAsync(ct);
        return Result<ExaminationDTO>.Success(await ToDtoAsync(examination));
    }

    public async Task<Result<ExaminationDTO>> SetGivenFileAsync(Guid id, Guid givenFileId, CancellationToken ct = default)
    {
        var examination = await _repository.GetByIdAsync(id, ct);
        if (examination is null)
            return Result<ExaminationDTO>.Failure("Không tìm thấy kỳ thi.", "EXAMINATION_NOT_FOUND");

        // From the first exam day on, the template students receive is fixed.
        if (examination.Status != ExaminationStatus.Draft ||
            VietnamTime.Today >= await GivenFileLocksOnAsync(examination, ct))
            return Result<ExaminationDTO>.Failure("Kỳ thi đã tới ngày thi hoặc đã kết thúc nên không đổi được given file.", "GIVEN_FILE_LOCKED");

        if (!await _db.GivenFiles.AnyAsync(f => f.GivenFileId == givenFileId, ct))
            return Result<ExaminationDTO>.Failure("Không tìm thấy given file.", "GIVEN_FILE_NOT_FOUND");

        examination.GivenFileId = givenFileId;
        examination.UpdatedDay = VietnamTime.Now;
        // The entity is tracked, so only the two changed columns are written.
        try
        {
            await _unitOfWork.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<ExaminationDTO>.Failure(
                "Kỳ thi vừa được thay đổi, hãy tải lại trang và thử lại.", "EXAMINATION_CONFLICT");
        }
        return Result<ExaminationDTO>.Success(await ToDtoAsync(examination));
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var examination = await _repository.GetByIdAsync(id, ct);
        if (examination is null)
            return Result.Failure("Examination not found.", "EXAMINATION_NOT_FOUND");

        if (await _repository.HasPaperSetsAsync(id, ct))
            return Result.Failure("Cannot delete an examination that has paper sets.", "EXAMINATION_HAS_MATERIALS");

        _repository.Remove(examination);
        await _unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }

    private async Task<string> GenerateCodeAsync(string semesterCode, ExaminationType type, CancellationToken ct)
    {
        var typeCode = type switch
        {
            ExaminationType.RE => "RE",
            ExaminationType.PE => "PE",
            ExaminationType.ThreeW => "3W",
            ExaminationType.RE_3W => "RE_3W",
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown examination type.")
        };

        do
        {
            var suffix = Random.Shared.Next(0, 1_000_000).ToString("D6");
            var code = $"{DefaultCourseCode}_{semesterCode}_{typeCode}_{suffix}";
            if (!await _repository.IsCodeExistsAsync(code, ct))
                return code;
        } while (true);
    }

    private static string? Validate(string name, ExaminationType type)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "Examination name is required.";
        if (!Enum.IsDefined(type))
            return "Invalid examination type.";
        return null;
    }

    // The first day anyone sits the examination: its start date, or an earlier session.
    private async Task<DateOnly> GivenFileLocksOnAsync(Examination examination, CancellationToken ct = default)
    {
        var firstSession = await _db.ExaminationSessions.AsNoTracking()
            .Where(s => s.ExaminationId == examination.ExaminationId && s.Status != ExaminationSessionStatus.CANCELLED)
            .MinAsync(s => (DateOnly?)s.StartDate, ct);
        return firstSession < examination.StartDate ? firstSession.Value : examination.StartDate;
    }

    private async Task<ExaminationDTO> ToDtoAsync(Examination examination)
    {
        var materials = await _paperSetRepository.FindAsync(m => m.ExaminationId == examination.ExaminationId && !m.IsDeleted);
        var paperSetIds = materials.Select(material => material.PaperSetId).ToList();
        var givenFile = examination.GivenFileId is null
            ? null
            : await _db.GivenFiles.AsNoTracking()
                .FirstOrDefaultAsync(f => f.GivenFileId == examination.GivenFileId);
        return new ExaminationDTO
        {
            GivenFileId = examination.GivenFileId,
            GivenFileName = givenFile?.DisplayName,
            GivenFileVersion = givenFile?.Version,
            GivenFileLocksOn = await GivenFileLocksOnAsync(examination),
            ExaminationId = examination.ExaminationId,
            Name = examination.Name,
            ExaminationType = examination.ExaminationType,
            StartDate = examination.StartDate,
            EndDate = examination.EndDate,
            CreatedDay = examination.CreatedDay,
            UpdatedDay = examination.UpdatedDay,
            Status = examination.Status,
            SemesterId = examination.SemesterId,
            PaperSetIds = paperSetIds
        };
    }

    private static (string Message, string Code)? ValidateMaterial(PaperSet? material, Guid semesterId)
    {
        if (material is null || material.IsDeleted)
            return ("Paper set not found.", "PAPER_SET_NOT_FOUND");
        return null;
    }

    private static List<Guid> GetRequestedPaperSetIds(IEnumerable<Guid>? paperSetIds, Guid? legacyPaperSetId)
    {
        var ids = paperSetIds
            ?.Where(id => id != Guid.Empty)
            .ToList() ?? [];

        if (legacyPaperSetId.HasValue && legacyPaperSetId.Value != Guid.Empty)
            ids.Add(legacyPaperSetId.Value);

        return ids.Distinct().ToList();
    }
    private async Task<IReadOnlyList<ExaminationPaperSetDTO>> LoadPaperSetsAsync(Guid examinationId, CancellationToken ct)
    {
        var paperSets = await _db.PaperSets.AsNoTracking()
            .Where(p => p.ExaminationId == examinationId && !p.IsDeleted)
            .OrderBy(p => p.PaperSetCode)
            .ToListAsync(ct);
        if (paperSets.Count == 0) return [];

        var uploaderIds = paperSets.Select(p => p.UploadedById).Distinct().ToList();
        var uploaders = await _db.Staff.AsNoTracking()
            .Where(s => uploaderIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, ct);

        return paperSets.Select(p =>
        {
            uploaders.TryGetValue(p.UploadedById, out var uploader);
            return new ExaminationPaperSetDTO
            {
                PaperSetId = p.PaperSetId,
                PaperSetCode = p.PaperSetCode,
                Description = p.Description,
                TotalQuestions = p.TotalQuestions,
                Status = p.Status,
                ExaminationId = p.ExaminationId,
                CreateById = p.UploadedById,
                LecturerName = uploader?.FullName ?? string.Empty,
                LecturerCode = uploader?.StaffCode ?? string.Empty,
                CreatedDate = p.CreatedDate,
                UpdatedDate = p.UpdatedDate
            };
        }).ToList();
    }
}