using Application.Common;
using Application.Common.Interfaces;
using Application.DTOs.Statuses;
using Application.Interfaces;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Application.Services;

/// <summary>
/// Moves date driven statuses forward, for the daily background run and the on demand API:
/// - a semester becomes Active on its start date and Closed after its end date;
/// - an examination becomes Ongoing on its start date (only from Draft) and Closed after its end
///   date (Draft or Ongoing only, so Completed and Cancelled are left alone);
/// - an examination session becomes ENDED after its start date;
/// - an assignment follows the deadline of its grading session: IN_PROGRESS while the deadline is
///   today or later, OVERDUE once it has passed. Completed and graded assignments are skipped, and
///   extending a deadline moves an OVERDUE assignment back to IN_PROGRESS.
/// </summary>
public sealed class StatusSyncService : IStatusSyncService
{
    private readonly IApplicationDbContext _db;

    public StatusSyncService(IApplicationDbContext db)
    {
        _db = db;
    }

    public async Task<Result<StatusSyncResultDto>> SyncAsync(
        CancellationToken ct = default, DateOnly? asOfDate = null)
    {
        // The test endpoint passes asOfDate so the rules can be exercised for any day; the daily
        // background run and POST /api/statuses/sync leave it null and get the real date.
        var today = asOfDate ?? VietnamTime.Today;
        var utcNow = VietnamTime.Now;
        var result = new StatusSyncResultDto { Today = today };

        await SyncSemestersAsync(today, utcNow, result, ct);
        await SyncExaminationsAsync(today, utcNow, result, ct);
        await SyncExaminationSessionsAsync(today, utcNow, result, ct);
        await SyncAssignmentsAsync(today, utcNow, result, ct);

        if (result.TotalUpdated > 0)
            await _db.SaveChangesAsync(ct);

        return Result<StatusSyncResultDto>.Success(result);
    }

    private async Task SyncSemestersAsync(
        DateOnly today, DateTime utcNow, StatusSyncResultDto result, CancellationToken ct)
    {
        // Only Upcoming and Active can move on; Closed is final and untouched.
        var semesters = await _db.Semesters
            .Where(s => s.Status == SemesterStatus.Upcoming || s.Status == SemesterStatus.Active)
            .Where(s => s.EndDate < today || (s.Status == SemesterStatus.Upcoming && s.StartDate <= today))
            .ToListAsync(ct);

        foreach (var semester in semesters)
        {
            var next = today > semester.EndDate
                ? SemesterStatus.Closed
                : SemesterStatus.Active;

            if (semester.Status == next)
                continue;

            semester.Status = next;
            semester.UpdatedDay = utcNow;
            result.SemestersUpdated++;
        }
    }

    private async Task SyncExaminationsAsync(
        DateOnly today, DateTime utcNow, StatusSyncResultDto result, CancellationToken ct)
    {
        // Draft and Ongoing move on; Closed, Completed and Cancelled keep their status.
        var examinations = await _db.Examinations
            .Where(e => e.Status == ExaminationStatus.Draft || e.Status == ExaminationStatus.Ongoing)
            .Where(e => e.EndDate < today || (e.Status == ExaminationStatus.Draft && e.StartDate <= today))
            .ToListAsync(ct);

        foreach (var examination in examinations)
        {
            var next = today > examination.EndDate
                ? ExaminationStatus.Closed
                : ExaminationStatus.Ongoing;

            if (examination.Status == next)
                continue;

            examination.Status = next;
            examination.UpdatedDay = utcNow;
            result.ExaminationsUpdated++;
        }
    }

    private async Task SyncExaminationSessionsAsync(
        DateOnly today, DateTime utcNow, StatusSyncResultDto result, CancellationToken ct)
    {
        var sessions = await _db.ExaminationSessions
            .Where(s => s.StartDate < today
                        && s.Status != ExaminationSessionStatus.ENDED
                        && s.Status != ExaminationSessionStatus.CANCELLED)
            .ToListAsync(ct);

        foreach (var session in sessions)
        {
            session.Status = ExaminationSessionStatus.ENDED;
            session.UpdatedDay = utcNow;
            result.ExaminationSessionsUpdated++;
        }
    }

    private async Task SyncAssignmentsAsync(
        DateOnly today, DateTime utcNow, StatusSyncResultDto result, CancellationToken ct)
    {
        // A monitor who already finished grading keeps COMPLETED or GRADED, whatever the date is.
        var assignments = await _db.Assignments
            .Include(a => a.GradingSession)
            .Where(a => a.Status != AssignmentStatus.COMPLETED
                        && a.Status != AssignmentStatus.GRADED
                        && a.GradingSession.Deadline != null)
            .ToListAsync(ct);

        foreach (var assignment in assignments)
        {
            var deadline = assignment.GradingSession.Deadline!.Value;
            var next = deadline < today
                ? AssignmentStatus.OVERDUE
                : AssignmentStatus.IN_PROGRESS;

            if (assignment.Status == next)
                continue;

            assignment.Status = next;
            assignment.UpdatedDate = utcNow;
            result.AssignmentsUpdated++;
        }
    }
}
