    using Application.Common;
    using Application.Common.Interfaces;
    using Application.DTOs.Examinations;
    using Application.Interfaces;
    using Domain.Entities;
    using Domain.Enums;
    using Microsoft.EntityFrameworkCore;

    namespace Application.Services;

    public sealed class ExaminationSessionService : IExaminationSessionService
    {
        // Sessions may share a day as long as their start times are far enough apart
        // (1 hour 30 minutes before or after every other session of the examination).
        private const int MinimumSessionGapMinutes = 90;

        private readonly IApplicationDbContext _db;
        private readonly IUnitOfWork _unitOfWork;
        private readonly IStudentCodeExcelReader _excelReader;

        public ExaminationSessionService(IApplicationDbContext db, IUnitOfWork unitOfWork, IStudentCodeExcelReader excelReader)
        {
            _db = db;
            _unitOfWork = unitOfWork;
            _excelReader = excelReader;
        }

        public async Task<Result<IReadOnlyList<ExaminationSessionDTO>>> GetByExaminationAsync(Guid examinationId, CancellationToken ct = default)
        {
            var sessions = await _db.ExaminationSessions
                .AsNoTracking()
                .Where(s => s.ExaminationId == examinationId)
                .Include(s => s.StudentExaminationSessions)
                .OrderBy(s => s.StartDate)
                .ThenBy(s => s.StartTime)
                .ToListAsync(ct);

            return Result<IReadOnlyList<ExaminationSessionDTO>>.Success(sessions.Select(session => Map(session)).ToList());
        }

        public async Task<Result<ExaminationSessionDTO>> GetByIdAsync(Guid examinationId, Guid sessionId, CancellationToken ct = default)
        {
            var session = await FindSessionAsync(examinationId, sessionId, ct);
            return session is null
                ? Result<ExaminationSessionDTO>.Failure("Examination session not found.", "EXAMINATION_SESSION_NOT_FOUND")
                : Result<ExaminationSessionDTO>.Success(Map(session));
        }

        public async Task<Result<ExaminationSessionDTO>> CreateAsync(Guid examinationId, CreateExaminationSessionRequest request, CancellationToken ct = default)
        {
            var examination = await _db.Examinations.FirstOrDefaultAsync(e => e.ExaminationId == examinationId, ct);
            if (examination is null)
                return Result<ExaminationSessionDTO>.Failure("Examination not found.", "EXAMINATION_NOT_FOUND");

            // Closed, completed and cancelled examinations are finished, so they accept no new session.
            if (examination.Status is ExaminationStatus.Closed or ExaminationStatus.Completed or ExaminationStatus.Cancelled)
                return Result<ExaminationSessionDTO>.Failure(
                    $"Cannot create an examination session for an examination that is {examination.Status}.",
                    "EXAMINATION_NOT_OPEN");

            if (string.IsNullOrWhiteSpace(request.ExaminationCode))
                return Result<ExaminationSessionDTO>.Failure("Examination code is required.", "INVALID_EXAMINATION_SESSION");
            var examinationCode = request.ExaminationCode.Trim();
            if (await IsExaminationCodeTakenAsync(examinationCode, null, ct))
                return Result<ExaminationSessionDTO>.Failure(
                    $"Examination code '{examinationCode}' already exists.", "EXAMINATION_CODE_DUPLICATE");
            if (!Enum.IsDefined(request.Status))
                return Result<ExaminationSessionDTO>.Failure("Invalid examination session status.", "INVALID_EXAMINATION_SESSION_STATUS");
            if (request.StartDate < examination.StartDate || request.StartDate > examination.EndDate)
                return Result<ExaminationSessionDTO>.Failure("Session date must be within the examination dates.", "SESSION_DATE_OUT_OF_EXAMINATION");

            if (await FindExaminationSharingDateAsync(examinationId, request.StartDate, ct) is { } otherExamination)
                return Result<ExaminationSessionDTO>.Failure(
                    $"Another examination ('{otherExamination}') already has a session on {request.StartDate:yyyy-MM-dd}. Sessions on the same day must belong to the same examination.",
                    "SESSION_DAY_CONFLICT");

            if (await HasSessionTooCloseAsync(examinationId, request.StartDate, request.StartTime, null, ct))
                return Result<ExaminationSessionDTO>.Failure(
                    $"Another session starts less than {MinimumSessionGapMinutes} minutes apart on the same day.",
                    "SESSION_TIME_CONFLICT");

            var paperSetId = NormalizeGuid(request.PaperSetId);
            if (paperSetId.HasValue)
            {
                var paperSet = await _db.PaperSets.FirstOrDefaultAsync(p => p.PaperSetId == paperSetId.Value && !p.IsDeleted, ct);
                if (paperSet is null)
                    return Result<ExaminationSessionDTO>.Failure("Paper set not found.", "PAPER_SET_NOT_FOUND");

                // The chosen paper set is marked as used. Another session or examination can still
                // choose it again, so this status does not lock the paper set.
                paperSet.Status = PaperSetStatus.Used;
                paperSet.UpdatedDate = VietnamTime.Now;
            }

            

            var studentIds = request.StudentIds.Where(id => id != Guid.Empty).Distinct().ToList();
            foreach (var studentId in studentIds)
            {
                if (!await _db.Students.AnyAsync(s => s.Id == studentId && !s.IsDeleted, ct))
                    return Result<ExaminationSessionDTO>.Failure("Student not found.", "STUDENT_NOT_FOUND");
            }

            if (await FindStudentsOutsideSemesterAsync(studentIds, examination.SemesterId, ct) is { Count: > 0 } outsideSemester)
                return Result<ExaminationSessionDTO>.Failure(
                    $"Every student must be enrolled in the semester of the examination. Not enrolled: {await DescribeStudentsAsync(outsideSemester, ct)}.",
                    "STUDENT_NOT_IN_SEMESTER");

            var session = new ExaminationSession
            {
                ExaminationId = examinationId,
                ExaminationCode = examinationCode,
                StartDate = request.StartDate,
                StartTime = request.StartTime,
                Status = request.Status,
                SemesterId = examination.SemesterId,
                PaperSetId = paperSetId,
                CreatedDay = VietnamTime.Now,
                UpdatedDay = VietnamTime.Now
            };

            foreach (var studentId in studentIds)
            {
                session.StudentExaminationSessions.Add(new StudentExaminationSession
                {
                    StudentId = studentId,
                    ExaminationSessionId = session.ExaminationSessionId,
                    ExaminationSession = session
                });
            }

            _db.ExaminationSessions.Add(session);
            await _unitOfWork.SaveChangesAsync(ct);
            return Result<ExaminationSessionDTO>.Success(Map(session));
        }

        public async Task<Result<ExaminationSessionImportResultDTO>> CreateWithStudentExcelAsync(
            Guid examinationId, CreateExaminationSessionRequest request, Stream excelStream,
            CancellationToken ct = default, PagedRequest? paging = null)
        {
            // A paper set can be used by only one examination session.
            var paperSetId = NormalizeGuid(request.PaperSetId);
            if (paperSetId.HasValue && await _db.ExaminationSessions.AnyAsync(s => s.PaperSetId == paperSetId.Value, ct))
                return Result<ExaminationSessionImportResultDTO>.Failure(
                    "This paper set already has an examination session. Choose another paper set.",
                    "PAPER_SET_HAS_SESSION");

            var resolved = await ResolveStudentCodesAsync(examinationId, excelStream, ct);
            if (!resolved.IsSuccess)
                return Result<ExaminationSessionImportResultDTO>.Failure(resolved.Error!, resolved.ErrorCode);

            // Create the session with the valid students (existing validation applies).
            request.StudentIds = resolved.Data!.StudentIds;
            var created = await CreateAsync(examinationId, request, ct);
            if (!created.IsSuccess)
                return Result<ExaminationSessionImportResultDTO>.Failure(created.Error!, created.ErrorCode);

            return Result<ExaminationSessionImportResultDTO>.Success(new ExaminationSessionImportResultDTO
            {
                Session = created.Data!,
                TotalRows = resolved.Data.TotalRows,
                ImportedStudents = resolved.Data.StudentIds.Count,
                Students = ToPage(resolved.Data.Students, paging),
                Errors = ToPage(resolved.Data.Errors.OrderBy(e => e.Row).ToList(), paging)
            });
        }

        // Dry run of the import: reports the students the file would add and every row that would be
        // skipped, without creating the session or writing anything.
        public async Task<Result<ExaminationSessionImportPreviewDTO>> PreviewWithStudentExcelAsync(
            Guid examinationId, Stream excelStream, CancellationToken ct = default, PagedRequest? paging = null)
        {
            var resolved = await ResolveStudentCodesAsync(examinationId, excelStream, ct);
            if (!resolved.IsSuccess)
                return Result<ExaminationSessionImportPreviewDTO>.Failure(resolved.Error!, resolved.ErrorCode);

            return Result<ExaminationSessionImportPreviewDTO>.Success(new ExaminationSessionImportPreviewDTO
            {
                ExaminationId = examinationId,
                TotalRows = resolved.Data!.TotalRows,
                Students = ToPage(resolved.Data.Students, paging),
                Errors = ToPage(resolved.Data.Errors.OrderBy(e => e.Row).ToList(), paging)
            });
        }

        private static PagedResult<T> ToPage<T>(IReadOnlyList<T> items, PagedRequest? paging)
        {
            var request = paging ?? new PagedRequest();
            return new PagedResult<T>
            {
                Items = items.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList(),
                TotalCount = items.Count,
                Page = request.Page,
                PageSize = request.PageSize
            };
        }

        // Reads the student codes and resolves them against the database; shared by the import and its preview.
        private async Task<Result<StudentCodeResolution>> ResolveStudentCodesAsync(
            Guid examinationId, Stream excelStream, CancellationToken ct)
        {
            IReadOnlyList<StudentCodeRow> rows;
            try
            {
                rows = _excelReader.Read(excelStream);
            }
            catch (InvalidDataException ex)
            {
                return Result<StudentCodeResolution>.Failure(ex.Message, "INVALID_EXCEL_FILE");
            }

            if (rows.Count == 0)
                return Result<StudentCodeResolution>.Failure("The Excel file contains no student codes.", "EXCEL_EMPTY");

            var errors = new List<StudentImportErrorDTO>();

            // 1. Drop duplicates inside the file (keep the first one, report the rest).
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var uniqueRows = new List<StudentCodeRow>();
            foreach (var row in rows)
            {
                if (seen.Add(row.Code))
                    uniqueRows.Add(row);
                else
                    errors.Add(new StudentImportErrorDTO
                    {
                        Row = row.RowNumber,
                        StudentCode = row.Code,
                        Message = $"Duplicate student code '{row.Code}' in the file; ignored."
                    });
            }

            // The session inherits the semester of the examination, so only students enrolled in
            // that semester can be imported into it.
            var semesterId = await _db.Examinations
                .AsNoTracking()
                .Where(e => e.ExaminationId == examinationId)
                .Select(e => (Guid?)e.SemesterId)
                .FirstOrDefaultAsync(ct);
            if (!semesterId.HasValue)
                return Result<StudentCodeResolution>.Failure("Examination not found.", "EXAMINATION_NOT_FOUND");

            // 2. Look all codes up in one query (case-insensitive).
            var codesUpper = uniqueRows.Select(r => r.Code.ToUpperInvariant()).ToList();
            var found = await _db.Students.AsNoTracking()
                .Where(s => !s.IsDeleted && codesUpper.Contains(s.StudentCode.ToUpper()))
                .Select(s => new
                {
                    s.Id,
                    s.StudentCode,
                    s.FullName,
                    IsEnrolled = _db.StudentSemesters.Any(x => x.StudentId == s.Id && x.SemesterId == semesterId.Value),
                    HasSessionInExamination = _db.StudentExaminationSessions.Any(a =>
                        a.StudentId == s.Id && a.ExaminationSession.ExaminationId == examinationId)
                })
                .ToListAsync(ct);
            var byCode = found
                .GroupBy(s => s.StudentCode.ToUpperInvariant())
                .ToDictionary(g => g.Key, g => g.First());

            // 3. Keep the valid ones, record the rest, but never stop.
            var students = new List<ExaminationSessionImportStudentDTO>();
            foreach (var row in uniqueRows)
            {
                if (!byCode.TryGetValue(row.Code.ToUpperInvariant(), out var student))
                {
                    errors.Add(new StudentImportErrorDTO
                    {
                        Row = row.RowNumber,
                        StudentCode = row.Code,
                        Message = $"Student code '{row.Code}' does not exist."
                    });
                }
                else if (!student.IsEnrolled)
                {
                    errors.Add(new StudentImportErrorDTO
                    {
                        Row = row.RowNumber,
                        StudentCode = row.Code,
                        Message = $"Student code '{row.Code}' is not enrolled in the semester of this examination; ignored."
                    });
                }
                else if (student.HasSessionInExamination)
                {
                    errors.Add(new StudentImportErrorDTO
                    {
                        Row = row.RowNumber,
                        StudentCode = row.Code,
                        Message = $"Student code '{row.Code}' already has an examination session in this examination; ignored."
                    });
                }
                else
                {
                    students.Add(new ExaminationSessionImportStudentDTO
                    {
                        Row = row.RowNumber,
                        StudentId = student.Id,
                        StudentCode = student.StudentCode,
                        FullName = student.FullName
                    });
                }
            }

            return Result<StudentCodeResolution>.Success(new StudentCodeResolution(
                TotalRows: rows.Count,
                StudentIds: students.Select(s => s.StudentId).ToList(),
                Students: students,
                Errors: errors.OrderBy(e => e.Row).ToList()));
        }

        public async Task<Result<ExaminationSessionDTO>> UpdateAsync(Guid examinationId, Guid sessionId, UpdateExaminationSessionRequest request, CancellationToken ct = default)
        {
            var session = await FindSessionAsync(examinationId, sessionId, ct);
            if (session is null)
                return Result<ExaminationSessionDTO>.Failure("Examination session not found.", "EXAMINATION_SESSION_NOT_FOUND");

            var examination = await _db.Examinations.FirstOrDefaultAsync(e => e.ExaminationId == examinationId, ct);
            if (examination is null)
                return Result<ExaminationSessionDTO>.Failure("Examination not found.", "EXAMINATION_NOT_FOUND");

            var code = request.ExaminationCode?.Trim();
            if (code is not null && string.IsNullOrWhiteSpace(code))
                return Result<ExaminationSessionDTO>.Failure("Examination code is required.", "INVALID_EXAMINATION_SESSION");
            if (!string.IsNullOrWhiteSpace(code) && await IsExaminationCodeTakenAsync(code, sessionId, ct))
                return Result<ExaminationSessionDTO>.Failure(
                    $"Examination code '{code}' already exists.", "EXAMINATION_CODE_DUPLICATE");

            var startDate = request.StartDate ?? session.StartDate;
            if (startDate < examination.StartDate || startDate > examination.EndDate)
                return Result<ExaminationSessionDTO>.Failure("Session date must be within the examination dates.", "SESSION_DATE_OUT_OF_EXAMINATION");

            if (await FindExaminationSharingDateAsync(examinationId, startDate, ct) is { } otherExamination)
                return Result<ExaminationSessionDTO>.Failure(
                    $"Another examination ('{otherExamination}') already has a session on {startDate:yyyy-MM-dd}. Sessions on the same day must belong to the same examination.",
                    "SESSION_DAY_CONFLICT");

            var startTime = request.StartTime ?? session.StartTime;
            if (await HasSessionTooCloseAsync(examinationId, startDate, startTime, sessionId, ct))
                return Result<ExaminationSessionDTO>.Failure(
                    $"Another session starts less than {MinimumSessionGapMinutes} minutes apart on the same day.",
                    "SESSION_TIME_CONFLICT");

            if (!string.IsNullOrWhiteSpace(code)) session.ExaminationCode = code;
            session.StartDate = startDate;
            session.StartTime = startTime;
            if (request.Status.HasValue)
            {
                if (!Enum.IsDefined(request.Status.Value))
                    return Result<ExaminationSessionDTO>.Failure("Invalid examination session status.", "INVALID_EXAMINATION_SESSION_STATUS");
                if (!StatusTransition.IsForward(session.Status, request.Status.Value))
                    return Result<ExaminationSessionDTO>.Failure(
                        StatusTransition.BuildErrorMessage("examination session", session.Status, request.Status.Value),
                        "INVALID_STATUS_TRANSITION");

                session.Status = request.Status.Value;
            }

            if (request.PaperSetId.HasValue)
            {
                var paperSetId = NormalizeGuid(request.PaperSetId);
                if (paperSetId.HasValue)
                {
                    var paperSet = await _db.PaperSets.FirstOrDefaultAsync(p => p.PaperSetId == paperSetId.Value && !p.IsDeleted, ct);
                    if (paperSet is null)
                        return Result<ExaminationSessionDTO>.Failure("Paper set not found.", "PAPER_SET_NOT_FOUND");

                    // The chosen paper set is marked as used and can still be chosen by other sessions.
                    paperSet.Status = PaperSetStatus.Used;
                    paperSet.UpdatedDate = VietnamTime.Now;
                }
                session.PaperSetId = paperSetId;
            }

            if (request.StudentIds is not null)
            {
                var studentIds = request.StudentIds.Where(id => id != Guid.Empty).Distinct().ToList();
                foreach (var studentId in studentIds)
                {
                    if (!await _db.Students.AnyAsync(s => s.Id == studentId && !s.IsDeleted, ct))
                        return Result<ExaminationSessionDTO>.Failure("Student not found.", "STUDENT_NOT_FOUND");
                }

                if (await FindStudentsOutsideSemesterAsync(studentIds, examination.SemesterId, ct) is { Count: > 0 } outsideSemester)
                    return Result<ExaminationSessionDTO>.Failure(
                        $"Every student must be enrolled in the semester of the examination. Not enrolled: {await DescribeStudentsAsync(outsideSemester, ct)}.",
                        "STUDENT_NOT_IN_SEMESTER");

                var existing = session.StudentExaminationSessions.ToList();
                foreach (var assignment in existing.Where(a => !studentIds.Contains(a.StudentId)))
                    _db.StudentExaminationSessions.Remove(assignment);
                foreach (var studentId in studentIds.Where(id => existing.All(a => a.StudentId != id)))
                    _db.StudentExaminationSessions.Add(new StudentExaminationSession { StudentId = studentId, ExaminationSessionId = sessionId });
            }

            session.UpdatedDay = VietnamTime.Now;
            await _unitOfWork.SaveChangesAsync(ct);
            return Result<ExaminationSessionDTO>.Success(await MapLoadedAsync(session, ct));
        }

        public async Task<Result> DeleteAsync(Guid examinationId, Guid sessionId, CancellationToken ct = default)
        {
            var session = await FindSessionAsync(examinationId, sessionId, ct);
            if (session is null)
                return Result.Failure("Examination session not found.", "EXAMINATION_SESSION_NOT_FOUND");

            _db.ExaminationSessions.Remove(session);
            await _unitOfWork.SaveChangesAsync(ct);
            return Result.Success();
        }

        // A session code is unique across all sessions. The check ignores case and surrounding
        // spaces on both sides, so old rows with padding cannot be duplicated.
        private Task<bool> IsExaminationCodeTakenAsync(string code, Guid? excludeSessionId, CancellationToken ct)
        {
            var normalized = code.Trim().ToLower();
            var query = _db.ExaminationSessions
                .Where(s => s.ExaminationCode.Trim().ToLower() == normalized);
            if (excludeSessionId.HasValue)
            {
                var excluded = excludeSessionId.Value;
                query = query.Where(s => s.ExaminationSessionId != excluded);
            }

            return query.AnyAsync(ct);
        }

        // The session belongs to the examination's semester, so a student can only attend it while
        // enrolled in that same semester.
        private async Task<List<Guid>> FindStudentsOutsideSemesterAsync(
            IReadOnlyCollection<Guid> studentIds, Guid semesterId, CancellationToken ct)
        {
            if (studentIds.Count == 0)
                return [];

            var enrolledIds = await _db.StudentSemesters
                .AsNoTracking()
                .Where(x => x.SemesterId == semesterId && studentIds.Contains(x.StudentId))
                .Select(x => x.StudentId)
                .Distinct()
                .ToListAsync(ct);

            return studentIds.Where(id => !enrolledIds.Contains(id)).ToList();
        }

        private async Task<string> DescribeStudentsAsync(IReadOnlyCollection<Guid> studentIds, CancellationToken ct)
        {
            var codes = await _db.Students
                .AsNoTracking()
                .Where(s => studentIds.Contains(s.Id))
                .OrderBy(s => s.StudentCode)
                .Select(s => s.StudentCode)
                .ToListAsync(ct);
            return codes.Count > 0 ? string.Join(", ", codes) : "unknown";
        }

        private async Task<ExaminationSession?> FindSessionAsync(Guid examinationId, Guid sessionId, CancellationToken ct)
            => await _db.ExaminationSessions
                .Include(s => s.StudentExaminationSessions)
                .FirstOrDefaultAsync(s => s.ExaminationId == examinationId && s.ExaminationSessionId == sessionId, ct);

        private async Task<ExaminationSessionDTO> MapLoadedAsync(ExaminationSession session, CancellationToken ct)
        {
            var studentIds = await _db.StudentExaminationSessions
                .AsNoTracking()
                .Where(a => a.ExaminationSessionId == session.ExaminationSessionId)
                .Select(a => a.StudentId)
                .ToListAsync(ct);
            return Map(session, studentIds);
        }

        public async Task<PagedResult<ExaminationSessionListItemDTO>> GetPagedAsync(PagedRequest request, CancellationToken ct = default)
        {
            var page = Math.Max(request.Page, 1);
            var pageSize = request.PageSize <= 0 ? 10 : Math.Min(request.PageSize, 100);

            var query = _db.ExaminationSessions.AsNoTracking();
            var totalCount = await query.CountAsync(ct);

            var sessions = await query
                .OrderByDescending(s => s.CreatedDay)
                .ThenByDescending(s => s.StartDate)
                .ThenByDescending(s => s.StartTime)
                .ThenBy(s => s.ExaminationSessionId)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync(ct);

            var items = await BuildListItemsAsync(sessions, ct);

            return new PagedResult<ExaminationSessionListItemDTO>
            {
                Items = items,
                TotalCount = totalCount,
                Page = page,
                PageSize = pageSize
            };
        }

        public async Task<Result<PagedResult<StudentExaminationSessionDTO>>> GetPagedByStudentAsync(
            Guid studentId, PagedRequest request, CancellationToken ct = default)
        {
            var student = await _db.Students
                .AsNoTracking()
                .Where(s => s.Id == studentId && !s.IsDeleted)
                .Select(s => new ExaminationSessionStudentDTO
                {
                    StudentId = s.Id,
                    StudentCode = s.StudentCode,
                    FullName = s.FullName,
                    Email = s.Email
                })
                .FirstOrDefaultAsync(ct);

            if (student is null)
                return Result<PagedResult<StudentExaminationSessionDTO>>.Failure("Student not found.", "STUDENT_NOT_FOUND");

            var page = Math.Max(request.Page, 1);
            var pageSize = request.PageSize <= 0 ? 10 : Math.Min(request.PageSize, 100);

            // Sessions the student is registered for, plus any session the student submitted to.
            var rosterSessionIds = await _db.StudentExaminationSessions
                .AsNoTracking()
                .Where(a => a.StudentId == studentId)
                .Select(a => a.ExaminationSessionId)
                .ToListAsync(ct);

            var submittedSessionIds = await _db.StudentSubmissions
                .AsNoTracking()
                .Where(s => s.StudentId == studentId && s.ExaminationSessionId.HasValue)
                .Select(s => s.ExaminationSessionId!.Value)
                .ToListAsync(ct);

            var sessionIds = rosterSessionIds
                .Union(submittedSessionIds)
                .ToList();

            var query = _db.ExaminationSessions
                .AsNoTracking()
                .Where(s => sessionIds.Contains(s.ExaminationSessionId));

            var totalCount = await query.CountAsync(ct);

            // Only this student's own information is selected, never the other attendees.
            var items = await query
                .OrderByDescending(s => s.StartDate)
                .ThenByDescending(s => s.StartTime)
                .ThenByDescending(s => s.CreatedDay)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(s => new StudentExaminationSessionDTO
                {
                    ExaminationSessionId = s.ExaminationSessionId,
                    ExaminationId = s.ExaminationId,
                    ExaminationCode = s.ExaminationCode,
                    StartDate = s.StartDate,
                    StartTime = s.StartTime,
                    Status = s.Status,
                    SemesterId = s.SemesterId,
                    PaperSetId = s.PaperSetId,
                    CreatedDay = s.CreatedDay,
                    UpdatedDay = s.UpdatedDay,
                    Semester = new ExaminationSessionSemesterDTO
                    {
                        SemesterId = s.Semester.SemesterId,
                        SemesterCode = s.Semester.SemesterCode,
                        Name = s.Semester.Name,
                        StartDate = s.Semester.StartDate,
                        EndDate = s.Semester.EndDate
                    },
                    Examination = new ExaminationSessionExaminationDTO
                    {
                        ExaminationId = s.Examination.ExaminationId,
                        Name = s.Examination.Name,
                        StartDate = s.Examination.StartDate,
                        EndDate = s.Examination.EndDate
                    }
                })
                .ToListAsync(ct);

            foreach (var item in items)
                item.Student = student;

            return Result<PagedResult<StudentExaminationSessionDTO>>.Success(new PagedResult<StudentExaminationSessionDTO>
            {
                Items = items,
                TotalCount = totalCount,
                Page = page,
                PageSize = pageSize
            });
        }

        // Adds the attendees, submission counts, semesters and examinations for one page of sessions (no N+1).
        private async Task<List<ExaminationSessionListItemDTO>> BuildListItemsAsync(
            IReadOnlyList<ExaminationSession> sessions,
            CancellationToken ct)
        {
            var sessionIds = sessions.Select(s => s.ExaminationSessionId).ToList();
            var semesterIds = sessions.Select(s => s.SemesterId).Distinct().ToList();
            var examinationIds = sessions.Select(s => s.ExaminationId).Distinct().ToList();

            var attendees = await _db.StudentExaminationSessions.AsNoTracking()
                .Where(a => sessionIds.Contains(a.ExaminationSessionId))
                .OrderBy(a => a.Student.StudentCode)
                .Select(a => new
                {
                    a.ExaminationSessionId,
                    StudentId = a.Student.Id,
                    a.Student.StudentCode,
                    a.Student.FullName,
                    a.Student.Email
                })
                .ToListAsync(ct);

            var studentsBySession = attendees
                .GroupBy(a => a.ExaminationSessionId)
                .ToDictionary(
                    g => g.Key,
                    g => (IReadOnlyList<ExaminationSessionStudentDTO>)g
                        .Select(a => new ExaminationSessionStudentDTO
                        {
                            StudentId = a.StudentId,
                            StudentCode = a.StudentCode,
                            FullName = a.FullName,
                            Email = a.Email
                        })
                        .ToList());

            var submissionCounts = await _db.StudentSubmissions.AsNoTracking()
                .Where(s => s.ExaminationSessionId.HasValue && sessionIds.Contains(s.ExaminationSessionId.Value))
                .GroupBy(s => s.ExaminationSessionId!.Value)
                .Select(g => new { ExaminationSessionId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.ExaminationSessionId, x => x.Count, ct);

            var semesters = await _db.Semesters.AsNoTracking()
                .Where(s => semesterIds.Contains(s.SemesterId))
                .Select(s => new ExaminationSessionSemesterDTO
                {
                    SemesterId = s.SemesterId,
                    SemesterCode = s.SemesterCode,
                    Name = s.Name,
                    StartDate = s.StartDate,
                    EndDate = s.EndDate
                })
                .ToDictionaryAsync(s => s.SemesterId, ct);

            var examinations = await _db.Examinations.AsNoTracking()
                .Where(e => examinationIds.Contains(e.ExaminationId))
                .Select(e => new ExaminationSessionExaminationDTO
                {
                    ExaminationId = e.ExaminationId,
                    Name = e.Name,
                    StartDate = e.StartDate,
                    EndDate = e.EndDate
                })
                .ToDictionaryAsync(e => e.ExaminationId, ct);

            return sessions.Select(session => new ExaminationSessionListItemDTO
            {
                ExaminationSessionId = session.ExaminationSessionId,
                ExaminationId = session.ExaminationId,
                ExaminationCode = session.ExaminationCode,
                StartDate = session.StartDate,
                StartTime = session.StartTime,
                Status = session.Status,
                SemesterId = session.SemesterId,
                PaperSetId = session.PaperSetId,
                CreatedDay = session.CreatedDay,
                UpdatedDay = session.UpdatedDay,
                TotalSubmission = submissionCounts.GetValueOrDefault(session.ExaminationSessionId),
                Students = studentsBySession.GetValueOrDefault(session.ExaminationSessionId) ?? [],
                Semester = semesters.GetValueOrDefault(session.SemesterId),
                Examination = examinations.GetValueOrDefault(session.ExaminationId)
            }).ToList();
        }

        public async Task<Result<ExaminationSessionResultsDTO>> GetResultsAsync(Guid examinationSessionId, CancellationToken ct = default)
        {
            var session = await _db.ExaminationSessions
                .AsNoTracking()
                .Where(s => s.ExaminationSessionId == examinationSessionId)
                .Select(s => new ExaminationSessionResultsDTO
                {
                    ExaminationSessionId = s.ExaminationSessionId,
                    ExaminationCode = s.ExaminationCode,
                    StartDate = s.StartDate,
                    StartTime = s.StartTime,
                    Status = s.Status,
                    Semester = new ExaminationSessionSemesterDTO
                    {
                        SemesterId = s.Examination.SemesterId,
                        SemesterCode = s.Examination.Semester.SemesterCode,
                        Name = s.Examination.Semester.Name,
                        StartDate = s.Examination.Semester.StartDate,
                        EndDate = s.Examination.Semester.EndDate
                    },
                    Examination = new ExaminationSessionExaminationDTO
                    {
                        ExaminationId = s.ExaminationId,
                        Name = s.Examination.Name,
                        StartDate = s.Examination.StartDate,
                        EndDate = s.Examination.EndDate
                    },
                    PaperSet = s.PaperSetId == null
                        ? null
                        : new ExaminationSessionPaperSetDTO
                        {
                            PaperSetId = s.PaperSet!.PaperSetId,
                            PaperSetCode = s.PaperSet.PaperSetCode
                        }
                })
                .FirstOrDefaultAsync(ct);

            if (session is null)
                return Result<ExaminationSessionResultsDTO>.Failure("Examination session not found.", "EXAMINATION_SESSION_NOT_FOUND");

            var submissions = await _db.StudentSubmissions
                .AsNoTracking()
                .Where(s => s.ExaminationSessionId == examinationSessionId)
                .Include(s => s.Student)
                .Include(s => s.SubmissionGradingHistories)
                    .ThenInclude(h => h.Details)
                        .ThenInclude(d => d.ParsedAnswer)
                            .ThenInclude(a => a.Question)
                .OrderBy(s => s.Student.StudentCode)
                .ToListAsync(ct);

            session.Results = submissions.Select(MapResult).ToList();
            return Result<ExaminationSessionResultsDTO>.Success(session);
        }

        private static ExaminationSessionStudentResultDTO MapResult(StudentSubmission submission)
        {
            var history = FindLecturerHistory(submission.SubmissionGradingHistories);

            return new ExaminationSessionStudentResultDTO
            {
                SubmissionId = submission.SubmissionId,
                Student = new ExaminationSessionResultStudentDTO
                {
                    StudentId = submission.StudentId,
                    StudentCode = submission.Student.StudentCode,
                    FullName = submission.Student.FullName
                },
                Grading = history is null
                    ? null
                    : new ExaminationSessionResultGradingDTO
                    {
                        HistoryId = history.HistoryId,
                        EvaluationType = history.EvaluationType,
                        Status = history.Status,
                        GradingRound = history.GradingRound,
                        LecturerScore = history.TotalScore ?? history.Details.Sum(d => d.Score),
                        GeneralFeedback = history.GeneralFeedback,
                        GradedAt = history.CreatedAt,
                        Questions = history.Details
                            .OrderBy(d => d.ParsedAnswer.Question.Title)
                            .Select(d => new ExaminationSessionQuestionScoreDTO
                            {
                                DetailId = d.DetailId,
                                EvaluationId = d.EvaluationId,
                                ParsedAnswerId = d.ParsedAnswerId,
                                QuestionId = d.ParsedAnswer.QuestionId,
                                QuestionTitle = d.ParsedAnswer.Question.Title,
                                MaxScore = d.ParsedAnswer.Question.Point,
                                Score = d.Score,
                                Comment = d.Comment
                            })
                            .ToList()
                    }
            };
        }

        // The lecturer's official grade wins; otherwise the latest lecturer entry (still in review) is used.
        private static SubmissionGradingHistory? FindLecturerHistory(IEnumerable<SubmissionGradingHistory> histories)
        {
            var lecturerHistories = histories
                .Where(h => h.EvaluationType == EvaluationType.Lecturer)
                .ToList();

            return lecturerHistories
                .Where(h => h.Status == SubmissionGradingHistoryStatus.OFFICIAL)
                .OrderByDescending(h => h.GradingRound)
                .ThenByDescending(h => h.CreatedAt)
                .FirstOrDefault()
                ?? lecturerHistories
                    .OrderByDescending(h => h.GradingRound)
                    .ThenByDescending(h => h.CreatedAt)
                    .FirstOrDefault();
        }

        public async Task<Result<ExaminationSessionStudentAssignmentResultDTO>> AssignStudentsAsync(
            Guid examinationSessionId,
            AssignStudentsToExaminationSessionRequest request,
            CancellationToken ct = default)
        {
            var sessionSemesterId = await _db.ExaminationSessions
                .AsNoTracking()
                .Where(s => s.ExaminationSessionId == examinationSessionId)
                .Select(s => (Guid?)s.SemesterId)
                .FirstOrDefaultAsync(ct);

            if (!sessionSemesterId.HasValue)
                return Result<ExaminationSessionStudentAssignmentResultDTO>.Failure(
                    "Examination session not found.", "EXAMINATION_SESSION_NOT_FOUND");

            var studentCodes = (request.StudentCodes ?? [])
                .Where(code => !string.IsNullOrWhiteSpace(code))
                .Select(code => code.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (studentCodes.Count == 0)
                return Result<ExaminationSessionStudentAssignmentResultDTO>.Failure(
                    "At least one student code is required.", "INVALID_STUDENTS");

            var foundByCode = await _db.Students
                .AsNoTracking()
                .Where(s => studentCodes.Contains(s.StudentCode) && !s.IsDeleted)
                .Select(s => new { s.Id, s.StudentCode })
                .ToListAsync(ct);

            var missingCodes = studentCodes
                .Where(code => !foundByCode.Any(s =>
                    s.StudentCode.Equals(code, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            if (missingCodes.Count > 0)
                return Result<ExaminationSessionStudentAssignmentResultDTO>.Failure(
                    $"Student code(s) not found: {string.Join(", ", missingCodes)}.", "STUDENT_NOT_FOUND");

            var resolvedIds = foundByCode
                .Select(s => s.Id)
                .Distinct()
                .ToList();

            // A student can only be added to a session of the semester they are enrolled in.
            var outsideSemesterIds = await FindStudentsOutsideSemesterAsync(resolvedIds, sessionSemesterId.Value, ct);
            if (outsideSemesterIds.Count > 0)
            {
                var outsideSemesterCodes = foundByCode
                    .Where(s => outsideSemesterIds.Contains(s.Id))
                    .Select(s => s.StudentCode)
                    .OrderBy(code => code)
                    .ToList();
                return Result<ExaminationSessionStudentAssignmentResultDTO>.Failure(
                    $"Student code(s) not enrolled in the semester of this session: {string.Join(", ", outsideSemesterCodes)}.",
                    "STUDENT_NOT_IN_SEMESTER");
            }

            var existingIds = await _db.StudentExaminationSessions
                .AsNoTracking()
                .Where(a => a.ExaminationSessionId == examinationSessionId)
                .Select(a => a.StudentId)
                .ToListAsync(ct);

            var existingSet = existingIds.ToHashSet();

            // Students already assigned to this session are skipped.
            var toAdd = resolvedIds
                .Where(id => !existingSet.Contains(id))
                .ToList();

            foreach (var studentId in toAdd)
            {
                _db.StudentExaminationSessions.Add(new StudentExaminationSession
                {
                    StudentId = studentId,
                    ExaminationSessionId = examinationSessionId
                });
            }

            if (toAdd.Count > 0)
                await _unitOfWork.SaveChangesAsync(ct);

            return Result<ExaminationSessionStudentAssignmentResultDTO>.Success(
                new ExaminationSessionStudentAssignmentResultDTO
                {
                    ExaminationSessionId = examinationSessionId,
                    AddedCount = toAdd.Count,
                    SkippedCount = resolvedIds.Count - toAdd.Count,
                    AddedStudentIds = toAdd
                });
        }

        // Students on the roster of one session, with the submission each one has in that session.
        public async Task<Result<ExaminationSessionMissingSubmissionsDTO>> GetMissingSubmissionsAsync(
            Guid examinationSessionId, CancellationToken ct = default)
        {
            var session = await _db.ExaminationSessions
                .AsNoTracking()
                .Where(s => s.ExaminationSessionId == examinationSessionId)
                .Select(s => new { s.ExaminationSessionId, s.ExaminationCode })
                .FirstOrDefaultAsync(ct);

            if (session is null)
                return Result<ExaminationSessionMissingSubmissionsDTO>.Failure(
                    "Examination session not found.", "EXAMINATION_SESSION_NOT_FOUND");

            var roster = await _db.StudentExaminationSessions
                .AsNoTracking()
                .Where(a => a.ExaminationSessionId == examinationSessionId)
                .Select(a => new ExaminationSessionSubmissionStudentDTO
                {
                    StudentId = a.StudentId,
                    StudentCode = a.Student.StudentCode,
                    FullName = a.Student.FullName,
                    Email = a.Student.Email
                })
                .OrderBy(s => s.StudentCode)
                .ToListAsync(ct);

            // A student can have more than one upload in a session; the first one counts.
            var submissionByStudent = (await _db.StudentSubmissions
                    .AsNoTracking()
                    .Where(s => s.ExaminationSessionId == examinationSessionId)
                    .Select(s => new { s.StudentId, s.SubmissionId })
                    .ToListAsync(ct))
                .GroupBy(s => s.StudentId)
                .ToDictionary(g => g.Key, g => g.First().SubmissionId);

            foreach (var student in roster)
                student.SubmissionId = submissionByStudent.TryGetValue(student.StudentId, out var submissionId)
                    ? submissionId
                    : null;

            var submitted = roster.Where(s => s.SubmissionId.HasValue).ToList();
            var missing = roster.Where(s => !s.SubmissionId.HasValue).ToList();

            return Result<ExaminationSessionMissingSubmissionsDTO>.Success(new ExaminationSessionMissingSubmissionsDTO
            {
                ExaminationSessionId = session.ExaminationSessionId,
                ExaminationCode = session.ExaminationCode,
                TotalStudents = roster.Count,
                SubmittedCount = submitted.Count,
                MissingCount = missing.Count,
                SubmittedStudents = submitted,
                MissingStudents = missing
            });
        }

        // Adds the students of an Excel file (student code column) to the roster of one session.
        // Only students enrolled in the semester of the session are added; every other row is reported.
        public async Task<Result<ExaminationSessionStudentImportResultDTO>> ImportStudentsFromExcelAsync(
            Guid examinationSessionId, Stream excelStream, CancellationToken ct = default)
        {
            var session = await _db.ExaminationSessions
                .AsNoTracking()
                .Where(s => s.ExaminationSessionId == examinationSessionId)
                .Select(s => new { s.ExaminationSessionId, s.SemesterId })
                .FirstOrDefaultAsync(ct);

            if (session is null)
                return Result<ExaminationSessionStudentImportResultDTO>.Failure(
                    "Examination session not found.", "EXAMINATION_SESSION_NOT_FOUND");

            IReadOnlyList<StudentCodeRow> rows;
            try
            {
                rows = _excelReader.Read(excelStream);
            }
            catch (InvalidDataException ex)
            {
                return Result<ExaminationSessionStudentImportResultDTO>.Failure(ex.Message, "INVALID_EXCEL_FILE");
            }

            if (rows.Count == 0)
                return Result<ExaminationSessionStudentImportResultDTO>.Failure(
                    "The Excel file contains no student codes.", "EXCEL_EMPTY");

            var result = new ExaminationSessionStudentImportResultDTO
            {
                ExaminationSessionId = examinationSessionId,
                TotalRows = rows.Count
            };

            // 1. Drop duplicates inside the file (keep the first one, report the rest).
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var uniqueRows = new List<StudentCodeRow>();
            foreach (var row in rows)
            {
                var code = row.Code.Trim();
                if (code.Length == 0)
                {
                    result.Errors.Add(new StudentImportErrorDTO
                    {
                        Row = row.RowNumber,
                        StudentCode = string.Empty,
                        Message = "Student code is required."
                    });
                }
                else if (seen.Add(code))
                {
                    uniqueRows.Add(new StudentCodeRow(row.RowNumber, code));
                }
                else
                {
                    result.Errors.Add(new StudentImportErrorDTO
                    {
                        Row = row.RowNumber,
                        StudentCode = code,
                        Message = $"Duplicate student code '{code}' in the file; ignored."
                    });
                }
            }

            // 2. Look all codes up in one query (case-insensitive).
            var codesUpper = uniqueRows.Select(r => r.Code.ToUpperInvariant()).ToList();
            var found = await _db.Students
                .AsNoTracking()
                .Where(s => !s.IsDeleted && codesUpper.Contains(s.StudentCode.ToUpper()))
                .Select(s => new
                {
                    s.Id,
                    s.StudentCode,
                    s.FullName,
                    IsEnrolled = _db.StudentSemesters.Any(x => x.StudentId == s.Id && x.SemesterId == session.SemesterId)
                })
                .ToListAsync(ct);
            var byCode = found
                .GroupBy(s => s.StudentCode.ToUpperInvariant())
                .ToDictionary(g => g.Key, g => g.First());

            var alreadyInSession = (await _db.StudentExaminationSessions
                    .AsNoTracking()
                    .Where(a => a.ExaminationSessionId == examinationSessionId)
                    .Select(a => a.StudentId)
                    .ToListAsync(ct))
                .ToHashSet();

            // 3. Add the valid rows, report the rest, but never stop.
            foreach (var row in uniqueRows)
            {
                if (!byCode.TryGetValue(row.Code.ToUpperInvariant(), out var student))
                {
                    result.Errors.Add(new StudentImportErrorDTO
                    {
                        Row = row.RowNumber,
                        StudentCode = row.Code,
                        Message = $"Student code '{row.Code}' does not exist."
                    });
                    continue;
                }

                if (!student.IsEnrolled)
                {
                    result.Errors.Add(new StudentImportErrorDTO
                    {
                        Row = row.RowNumber,
                        StudentCode = row.Code,
                        Message = $"Student code '{row.Code}' is not enrolled in the semester of this examination session; ignored."
                    });
                    continue;
                }

                if (!alreadyInSession.Add(student.Id))
                {
                    result.Errors.Add(new StudentImportErrorDTO
                    {
                        Row = row.RowNumber,
                        StudentCode = row.Code,
                        Message = $"Student code '{row.Code}' is already in this examination session; ignored."
                    });
                    continue;
                }

                _db.StudentExaminationSessions.Add(new StudentExaminationSession
                {
                    StudentId = student.Id,
                    ExaminationSessionId = examinationSessionId
                });
                result.ImportedStudents.Add(new ExaminationSessionImportStudentDTO
                {
                    Row = row.RowNumber,
                    StudentId = student.Id,
                    StudentCode = student.StudentCode,
                    FullName = student.FullName
                });
            }

            result.ImportedCount = result.ImportedStudents.Count;
            result.SkippedCount = result.Errors.Count;

            if (result.ImportedCount > 0)
                await _unitOfWork.SaveChangesAsync(ct);

            return Result<ExaminationSessionStudentImportResultDTO>.Success(result);
        }

        private static ExaminationSessionDTO Map(ExaminationSession session, IReadOnlyList<Guid>? studentIds = null) => new()
        {
            ExaminationSessionId = session.ExaminationSessionId,
            ExaminationId = session.ExaminationId,
            ExaminationCode = session.ExaminationCode,
            StartDate = session.StartDate,
            StartTime = session.StartTime,
            Status = session.Status,
            SemesterId = session.SemesterId,
            CreatedDay = session.CreatedDay,
            UpdatedDay = session.UpdatedDay,
            PaperSetId = session.PaperSetId,
            StudentIds = studentIds?.ToList() ?? session.StudentExaminationSessions.Select(a => a.StudentId).ToList()
        };

        // A day can be shared by many sessions of the same examination, but never by another
        // examination: its students would otherwise sit two different exams on the same day.
        private async Task<string?> FindExaminationSharingDateAsync(
            Guid examinationId,
            DateOnly startDate,
            CancellationToken ct)
            => await _db.ExaminationSessions
                .AsNoTracking()
                .Where(s => s.StartDate == startDate && s.ExaminationId != examinationId)
                .OrderBy(s => s.Examination.Name)
                .Select(s => s.Examination.Name)
                .FirstOrDefaultAsync(ct);

        // Multiple sessions are allowed on one day, but each must start at least
        // MinimumSessionGapMinutes before or after every other session of the examination that day.
        private async Task<bool> HasSessionTooCloseAsync(
            Guid examinationId,
            DateOnly startDate,
            TimeOnly startTime,
            Guid? excludedSessionId,
            CancellationToken ct)
        {
            var query = _db.ExaminationSessions
                .AsNoTracking()
                .Where(s => s.ExaminationId == examinationId && s.StartDate == startDate);

            if (excludedSessionId.HasValue)
                query = query.Where(s => s.ExaminationSessionId != excludedSessionId.Value);

            var startTimes = await query.Select(s => s.StartTime).ToListAsync(ct);

            return startTimes.Any(existing =>
                Math.Abs(existing.Ticks - startTime.Ticks) < MinimumSessionGapMinutes * TimeSpan.TicksPerMinute);
        }

        // What one Excel import resolves to: the valid students and every row that was skipped.
        private sealed record StudentCodeResolution(
            int TotalRows,
            List<Guid> StudentIds,
            List<ExaminationSessionImportStudentDTO> Students,
            List<StudentImportErrorDTO> Errors);

        private static Guid? NormalizeGuid(Guid? id) => id.HasValue && id.Value != Guid.Empty ? id.Value : null;
    }
