using Application.Common;
using Application.Common.Interfaces;
using Application.DTOs.Assignments;
using Application.DTOs.GradingSession;
using Application.Interfaces;
using Domain.Entities;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Application.Services;

public sealed class GradingSessionService : IGradingSessionService
{
    private readonly IApplicationDbContext _db;
    private readonly IUnitOfWork _unitOfWork;

    public GradingSessionService(IApplicationDbContext db, IUnitOfWork unitOfWork)
    {
        _db = db;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<IReadOnlyList<GradingSessionDTO>>> GetByExaminationSessionAsync(Guid examinationSessionId, CancellationToken ct = default)
    {
        if (!await ExaminationSessionExistsAsync(examinationSessionId, ct))
            return Result<IReadOnlyList<GradingSessionDTO>>.Failure("Examination session not found.", "EXAMINATION_SESSION_NOT_FOUND");

        var sessions = await _db.GradingSessions
            .AsNoTracking()
            .Where(session => session.ExaminationSessionId == examinationSessionId)
            .OrderByDescending(session => session.CreatedDate)
            .ToListAsync(ct);

        var counts = await CountSubmissionsAsync(sessions, ct);
        return Result<IReadOnlyList<GradingSessionDTO>>.Success(
            sessions.Select(s => Map(s, counts)).ToList());
    }

    public async Task<PagedResult<GradingSessionDTO>> GetAllAsync(
        PagedRequest request,
        CancellationToken ct = default)
    {
        var query = _db.GradingSessions
            .AsNoTracking()
            .OrderByDescending(g => g.CreatedDate)
            .ThenBy(g => g.Title);

        var totalCount = await query.CountAsync(ct);

        var sessions = await query
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToListAsync(ct);

        var counts = await CountSubmissionsAsync(sessions, ct);

        return new PagedResult<GradingSessionDTO>
        {
            Items = sessions.Select(s => Map(s, counts)).ToList(),
            TotalCount = totalCount,
            Page = request.Page,
            PageSize = request.PageSize
        };
    }

    public async Task<PagedResult<MonitorGradingSessionDTO>> GetByMonitorAsync(
        Guid monitorId,
        PagedRequest request,
        CancellationToken ct = default)
    {
        var monitorExists = await _db.Staff
            .AsNoTracking()
            .AnyAsync(s =>
                s.Id == monitorId &&
                !s.IsDeleted &&
                s.Role == UserRole.Monitor, ct);

        if (!monitorExists)
            throw new KeyNotFoundException("Monitor not found.");

        var query = _db.GradingSessions
            .AsNoTracking()
            .Where(g => _db.Assignments.Any(a =>
                a.GradingSessionId == g.GradingSessionId &&
                a.StaffId == monitorId));

        var totalCount = await query.CountAsync(ct);

        var sessions = await query
            .OrderByDescending(g => g.CreatedDate)
            .ThenBy(g => g.Title)
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToListAsync(ct);

        var gradingSessionIds = sessions
            .Select(g => g.GradingSessionId)
            .ToList();

        var assignments = await _db.Assignments
            .AsNoTracking()
            .Where(a =>
                a.StaffId == monitorId &&
                gradingSessionIds.Contains(a.GradingSessionId))
            .OrderBy(a => a.AssignedDate)
            .ToListAsync(ct);

        var assignmentsBySession = assignments.ToLookup(a => a.GradingSessionId);

        var submissionIds = assignments
            .Select(a => a.SubmissionId)
            .Distinct()
            .ToList();

        var studentsBySubmission = (await _db.StudentSubmissions
                .AsNoTracking()
                .Where(s => submissionIds.Contains(s.SubmissionId))
                .Select(s => new
                {
                    s.SubmissionId,
                    s.Student.StudentCode,
                    s.Student.FullName
                })
                .ToListAsync(ct))
            .ToDictionary(
                s => s.SubmissionId,
                s => (Code: s.StudentCode, Name: s.FullName));

        var items = sessions.Select(g =>
        {
            var mine = assignmentsBySession[g.GradingSessionId]
                .Select(a => MapAssignment(
                    a,
                    studentsBySubmission.GetValueOrDefault(
                        a.SubmissionId,
                        (Code: string.Empty, Name: string.Empty))))
                .ToList();

            return new MonitorGradingSessionDTO
            {
                GradingSessionId = g.GradingSessionId,
                ExaminationSessionId = g.ExaminationSessionId,
                Title = g.Title,
                Type = g.Type,
                CreatedDate = g.CreatedDate,
                UpdatedDate = g.UpdatedDate,
                Deadline = g.Deadline,
                NumberSubmissions = g.NumberSubmissions,
                AssignedCount = mine.Count,
                Assignments = mine
            };
        }).ToList();

        return new PagedResult<MonitorGradingSessionDTO>
        {
            Items = items,
            TotalCount = totalCount,
            Page = request.Page,
            PageSize = request.PageSize
        };
    }

    public async Task<Result<GradingSessionDTO>> GetByIdAsync(Guid examinationSessionId, Guid gradingSessionId, CancellationToken ct = default)
    {
        var session = await FindAsync(examinationSessionId, gradingSessionId, ct);
        if (session is null)
            return Result<GradingSessionDTO>.Failure("Grading session not found.", "GRADING_SESSION_NOT_FOUND");

        var counts = await CountSubmissionsAsync([session], ct);
        return Result<GradingSessionDTO>.Success(Map(session, counts));
    }

    public async Task<Result<GradingSessionDTO>> CreateAsync(Guid examinationSessionId, CreateGradingSessionRequest request, CancellationToken ct = default)
    {
        var examinationSession = await _db.ExaminationSessions
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.ExaminationSessionId == examinationSessionId, ct);

        if (examinationSession is null)
            return Result<GradingSessionDTO>.Failure("Examination session not found.", "EXAMINATION_SESSION_NOT_FOUND");

        // Grading can only start after the examination session has ended.
        if (examinationSession.Status != Domain.Enums.ExaminationSessionStatus.ENDED)
            return Result<GradingSessionDTO>.Failure(
                "A grading session can only be created for an examination session that has ended.",
                "EXAMINATION_SESSION_NOT_ENDED");

        var title = ValidateTitle(request.Title);
        if (title is null)
            return Result<GradingSessionDTO>.Failure("Title is required and must be 200 characters or fewer.", "INVALID_GRADING_SESSION_TITLE");

        if (!Enum.IsDefined(request.Type))
            return Result<GradingSessionDTO>.Failure("Invalid grading session type.", "INVALID_GRADING_SESSION_TYPE");

        var today = DateOnly.FromDateTime(VietnamTime.Now);
        if (request.Deadline == default || request.Deadline <= today)
            return Result<GradingSessionDTO>.Failure("Deadline is required and must be in the future.", "INVALID_GRADING_SESSION_DEADLINE");

        // A re-grade session covers only papers whose appeal was approved; a normal grading
        // session covers every submission of the examination session.
        var numberSubmissions = request.Type == GradingSessionType.ReGrade
            ? await _db.Applications
                .AsNoTracking()
                .CountAsync(
                    application => application.Status == ApplicationStatus.APPROVED
                                   && application.StudentSubmission.ExaminationSessionId == examinationSessionId,
                    ct)
            : await _db.StudentSubmissions
                .AsNoTracking()
                .CountAsync(s => s.ExaminationSessionId == examinationSessionId, ct);

        var session = new GradingSession
        {
            ExaminationSessionId = examinationSessionId,
            Title = title,
            Type = request.Type,
            CreatedDate = today,
            UpdatedDate = today,
            Deadline = request.Deadline,
            NumberSubmissions = numberSubmissions
        };

        _db.GradingSessions.Add(session);
        await _unitOfWork.SaveChangesAsync(ct);

        var counts = await CountSubmissionsAsync([session], ct);
        return Result<GradingSessionDTO>.Success(Map(session, counts));
    }

    public async Task<Result<GradingSessionDTO>> UpdateAsync(
        Guid examinationSessionId,
        UpdateGradingSessionRequest request,
        Guid? gradingSessionId = null,
        CancellationToken ct = default)
    {
        var session = gradingSessionId.HasValue
            ? await _db.GradingSessions.FirstOrDefaultAsync(
                s => s.GradingSessionId == gradingSessionId.Value && s.ExaminationSessionId == examinationSessionId,
                ct)
            : await _db.GradingSessions.FirstOrDefaultAsync(
                s => s.ExaminationSessionId == examinationSessionId,
                ct);

        if (session is null)
            return Result<GradingSessionDTO>.Failure(
                "Grading session not found.",
                "GRADING_SESSION_NOT_FOUND");

        if (request.Title is not null)
        {
            var title = ValidateTitle(request.Title);
            if (title is null)
                return Result<GradingSessionDTO>.Failure("Title is required and must be 200 characters or fewer.", "INVALID_GRADING_SESSION_TITLE");
            session.Title = title;
        }
        if (request.Type.HasValue)
        {
            if (!Enum.IsDefined(request.Type.Value))
                return Result<GradingSessionDTO>.Failure("Invalid grading session type.", "INVALID_GRADING_SESSION_TYPE");
            session.Type = request.Type.Value;
        }
        if (request.Deadline.HasValue)
            session.Deadline = request.Deadline.Value;
        if (request.NumberSubmissions.HasValue)
        {
            if (request.NumberSubmissions.Value < 0)
                return Result<GradingSessionDTO>.Failure("Number of submissions cannot be negative.", "INVALID_NUMBER_SUBMISSIONS");
            session.NumberSubmissions = request.NumberSubmissions.Value;
        }

        session.UpdatedDate = DateOnly.FromDateTime(VietnamTime.Now);
        await _unitOfWork.SaveChangesAsync(ct);

        var counts = await CountSubmissionsAsync([session], ct);
        return Result<GradingSessionDTO>.Success(Map(session, counts));
    }

    public async Task<Result> DeleteAsync(Guid examinationSessionId, Guid gradingSessionId, CancellationToken ct = default)
    {
        var session = await FindAsync(examinationSessionId, gradingSessionId, ct);
        if (session is null)
            return Result.Failure("Grading session not found.", "GRADING_SESSION_NOT_FOUND");

        _db.GradingSessions.Remove(session);
        await _unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }

    private async Task<bool> ExaminationSessionExistsAsync(Guid examinationSessionId, CancellationToken ct)
        => await _db.ExaminationSessions.AsNoTracking().AnyAsync(
            session => session.ExaminationSessionId == examinationSessionId,
            ct);

    private async Task<GradingSession?> FindAsync(
        Guid examinationSessionId,
        Guid gradingSessionId,
        CancellationToken ct)
    {
        return await _db.GradingSessions.FirstOrDefaultAsync(
            session =>
                session.GradingSessionId == gradingSessionId &&
                session.ExaminationSessionId == examinationSessionId,
            ct);
    }

    private static string? ValidateTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        var trimmed = title.Trim();
        return trimmed.Length <= 200 ? trimmed : null;
    }

    // How many papers a grading session covers, and how many of them can still be assigned to it.
    private readonly record struct SessionCounts(int NumberSubmissions, int UnassignedSubmissions);

    // Counts, for each grading session, the submissions it covers and the ones that can still be
    // assigned to it: papers no assignment covers yet and papers another grading session has not
    // taken. A paper already in another grading session is therefore not unassigned here.
    // A re-grade session works differently: it covers only papers whose appeal was approved (those
    // come from an earlier grading session), and only another re-grade session takes them away.
    private async Task<Dictionary<Guid, SessionCounts>> CountSubmissionsAsync(
        IReadOnlyCollection<GradingSession> sessions,
        CancellationToken ct)
    {
        if (sessions.Count == 0)
            return [];

        var examinationSessionIds = sessions.Select(s => s.ExaminationSessionId).Distinct().ToList();

        var submissionsByExaminationSession = (await _db.StudentSubmissions
                .AsNoTracking()
                .Where(s => s.ExaminationSessionId.HasValue && examinationSessionIds.Contains(s.ExaminationSessionId.Value))
                .Select(s => new { s.SubmissionId, s.ExaminationSessionId })
                .ToListAsync(ct))
            .GroupBy(s => s.ExaminationSessionId!.Value)
            .ToDictionary(g => g.Key, g => g.Select(x => x.SubmissionId).ToList());

        // Every assignment of these examination sessions, whichever grading session holds it.
        var assignments = await _db.Assignments
            .AsNoTracking()
            .Where(a => a.Submission.ExaminationSessionId.HasValue
                        && examinationSessionIds.Contains(a.Submission.ExaminationSessionId.Value))
            .Select(a => new { a.SubmissionId, a.GradingSession.Type })
            .ToListAsync(ct);

        var takenByAnyGradingSession = assignments
            .Select(a => a.SubmissionId)
            .ToHashSet();

        var takenByReGradeSession = assignments
            .Where(a => a.Type == GradingSessionType.ReGrade)
            .Select(a => a.SubmissionId)
            .ToHashSet();

        // Only papers whose appeal was approved can be re-graded.
        var approvedSubmissionIds = (await _db.Applications
                .AsNoTracking()
                .Where(application => application.Status == ApplicationStatus.APPROVED
                                      && application.StudentSubmission.ExaminationSessionId.HasValue
                                      && examinationSessionIds.Contains(application.StudentSubmission.ExaminationSessionId.Value))
                .Select(application => application.SubmissionId)
                .ToListAsync(ct))
            .ToHashSet();

        var result = new Dictionary<Guid, SessionCounts>();
        foreach (var session in sessions)
        {
            var submissions = submissionsByExaminationSession.GetValueOrDefault(session.ExaminationSessionId);
            if (submissions is null)
            {
                result[session.GradingSessionId] = new SessionCounts(session.NumberSubmissions, 0);
                continue;
            }

            if (session.Type == GradingSessionType.ReGrade)
            {
                var reGradable = submissions.Where(approvedSubmissionIds.Contains).ToList();

                result[session.GradingSessionId] = new SessionCounts(
                    reGradable.Count,
                    reGradable.Count(id => !takenByReGradeSession.Contains(id)));
                continue;
            }

            result[session.GradingSessionId] = new SessionCounts(
                session.NumberSubmissions,
                submissions.Count(id => !takenByAnyGradingSession.Contains(id)));
        }

        return result;
    }

    private static GradingSessionDTO Map(
        GradingSession session,
        IReadOnlyDictionary<Guid, SessionCounts> counts)
    {
        var sessionCounts = counts.TryGetValue(session.GradingSessionId, out var found)
            ? found
            : new SessionCounts(session.NumberSubmissions, 0);

        return new GradingSessionDTO
        {
            GradingSessionId = session.GradingSessionId,
            ExaminationSessionId = session.ExaminationSessionId,
            Title = session.Title,
            Type = session.Type,
            CreatedDate = session.CreatedDate,
            UpdatedDate = session.UpdatedDate,
            Deadline = session.Deadline,
            NumberSubmissions = sessionCounts.NumberSubmissions,
            UnassignedSubmissions = sessionCounts.UnassignedSubmissions
        };
    }

    private static AssignmentDTO MapAssignment(
        Assignment assignment,
        (string Code, string Name) student) => new()
    {
        AssignmentId = assignment.AssignmentId,
        GradingSessionId = assignment.GradingSessionId,
        SubmissionId = assignment.SubmissionId,
        StaffId = assignment.StaffId,
        StudentCode = student.Code,
        StudentName = student.Name,
        Status = assignment.Status,
        AssignedDate = assignment.AssignedDate,
        UpdatedDate = assignment.UpdatedDate
    };
}
