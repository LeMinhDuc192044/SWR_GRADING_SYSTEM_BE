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

        // A grading session with no paper to grade would stay empty, so it is refused.
        if (numberSubmissions == 0)
            return Result<GradingSessionDTO>.Failure(
                request.Type == GradingSessionType.ReGrade
                    ? "The examination session has no approved re-grade application to grade."
                    : "The examination session has no submission to grade.",
                "NO_SUBMISSION_IN_EXAMINATION_SESSION");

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

        var linkedCount = await LinkSubmissionsAsync(session, ct);

        // No paper could join (for example every approved paper was already re-graded once),
        // so the session would stay empty and is refused.
        if (linkedCount == 0)
        {
            _db.GradingSessions.Remove(session);
            return Result<GradingSessionDTO>.Failure(
                request.Type == GradingSessionType.ReGrade
                    ? "The examination session has no approved re-grade application to grade."
                    : "The examination session has no submission to grade.",
                "NO_SUBMISSION_IN_EXAMINATION_SESSION");
        }

        // The linked papers are what the session covers.
        session.NumberSubmissions = linkedCount;

        await _unitOfWork.SaveChangesAsync(ct);

        var counts = await CountSubmissionsAsync([session], ct);
        return Result<GradingSessionDTO>.Success(Map(session, counts));
    }

    // Every paper of the examination session joins the new grading session, and both the
    // submission and the join row store the status that the paper has in that session.
    // A paper already in a grading session cannot join another one, except that it can join
    // one re-grade session, and only once. Returns how many papers joined.
    private async Task<int> LinkSubmissionsAsync(GradingSession session, CancellationToken ct)
    {
        var examinationSessionId = session.ExaminationSessionId;

        // Papers already linked to a grading session of this examination session.
        var existingLinks = await (
                from link in _db.GradingSessionStudentSubmissions
                join gradingSession in _db.GradingSessions
                    on link.GradingSessionId equals gradingSession.GradingSessionId
                where gradingSession.ExaminationSessionId == examinationSessionId
                select new { link.SubmissionId, link.GradingSessionType })
            .AsNoTracking()
            .ToListAsync(ct);

        // Papers that only have an assignment (created before the join table was filled) count too.
        var assignedLinks = await (
                from assignment in _db.Assignments
                join gradingSession in _db.GradingSessions
                    on assignment.GradingSessionId equals gradingSession.GradingSessionId
                where gradingSession.ExaminationSessionId == examinationSessionId
                select new { assignment.SubmissionId, GradingSessionType = gradingSession.Type })
            .AsNoTracking()
            .ToListAsync(ct);

        var knownLinks = existingLinks.Concat(assignedLinks).ToList();
        var takenIds = knownLinks.Select(link => link.SubmissionId).ToHashSet();
        var reGradedIds = knownLinks
            .Where(link => link.GradingSessionType == GradingSessionType.ReGrade)
            .Select(link => link.SubmissionId)
            .ToHashSet();

        var candidateQuery = _db.StudentSubmissions
            .Where(submission => submission.ExaminationSessionId == examinationSessionId);

        // A re-grade session covers only papers whose appeal was approved.
        if (session.Type == GradingSessionType.ReGrade)
        {
            candidateQuery = candidateQuery.Where(submission => _db.Applications.Any(application =>
                application.SubmissionId == submission.SubmissionId
                && application.Status == ApplicationStatus.APPROVED));
        }

        var candidateIds = await candidateQuery
            .OrderBy(submission => submission.CreatedDate)
            .Select(submission => submission.SubmissionId)
            .ToListAsync(ct);

        candidateIds = session.Type == GradingSessionType.ReGrade
            ? candidateIds.Where(id => !reGradedIds.Contains(id)).ToList()
            : candidateIds.Where(id => !takenIds.Contains(id)).ToList();

        if (candidateIds.Count == 0)
            return 0;

        var targetStatus = session.Type == GradingSessionType.ReGrade
            ? SubmissionStatus.ReGrade
            : SubmissionStatus.Grading;

        var submissions = await _db.StudentSubmissions
            .Where(submission => candidateIds.Contains(submission.SubmissionId))
            .ToListAsync(ct);

        var now = VietnamTime.Now;
        foreach (var submission in submissions)
        {
            // Status moves forward only, so a paper that is already final keeps its status.
            if (submission.Status < targetStatus)
            {
                submission.Status = targetStatus;
                submission.UpdatedDate = now;
            }

            _db.GradingSessionStudentSubmissions.Add(new GradingSessionStudentSubmission
            {
                SubmissionId = submission.SubmissionId,
                GradingSessionId = session.GradingSessionId,
                GradingSessionType = session.Type,
                SubmissionStatus = submission.Status
            });
        }

        return submissions.Count;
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

        // The papers of a deleted grading session leave it, so they can join another session.
        var links = await _db.GradingSessionStudentSubmissions
            .Where(link => link.GradingSessionId == gradingSessionId)
            .ToListAsync(ct);

        if (links.Count > 0)
            _db.GradingSessionStudentSubmissions.RemoveRange(links);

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

    // Counts, for each grading session, the papers it covers and the ones that can still be
    // assigned to it. The linked papers (GradingSessionStudentSubmission) are the source of truth:
    // a session covers its linked papers, and a linked paper is unassigned until an assignment of
    // this same grading session covers it.
    private async Task<Dictionary<Guid, SessionCounts>> CountSubmissionsAsync(
        IReadOnlyCollection<GradingSession> sessions,
        CancellationToken ct)
    {
        if (sessions.Count == 0)
            return [];

        var gradingSessionIds = sessions.Select(s => s.GradingSessionId).ToList();

        var links = await _db.GradingSessionStudentSubmissions
            .AsNoTracking()
            .Where(link => gradingSessionIds.Contains(link.GradingSessionId))
            .Select(link => new { link.GradingSessionId, link.SubmissionId })
            .ToListAsync(ct);

        var assignedPapers = (await _db.Assignments
                .AsNoTracking()
                .Where(assignment => gradingSessionIds.Contains(assignment.GradingSessionId))
                .Select(assignment => new { assignment.GradingSessionId, assignment.SubmissionId })
                .ToListAsync(ct))
            .Select(assignment => (assignment.GradingSessionId, assignment.SubmissionId))
            .ToHashSet();

        var result = new Dictionary<Guid, SessionCounts>();
        foreach (var session in sessions)
        {
            var linkedPapers = links
                .Where(link => link.GradingSessionId == session.GradingSessionId)
                .ToList();

            // A session created before the join table was filled keeps its stored count.
            if (linkedPapers.Count == 0)
            {
                result[session.GradingSessionId] = new SessionCounts(session.NumberSubmissions, 0);
                continue;
            }

            result[session.GradingSessionId] = new SessionCounts(
                linkedPapers.Count,
                linkedPapers.Count(link => !assignedPapers.Contains((link.GradingSessionId, link.SubmissionId))));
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
