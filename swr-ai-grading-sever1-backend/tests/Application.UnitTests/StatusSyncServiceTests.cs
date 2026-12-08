using Application.Common;
using Application.Services;
using Application.UnitTests.Helpers;
using Domain.Entities;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Application.UnitTests;

/// <summary>
/// The date driven status rules shared by the daily background run and POST /api/statuses/sync.
/// Dates are seeded relative to the current Vietnam date, so the tests do not depend on the day
/// they run.
/// </summary>
public class StatusSyncServiceTests
{
    private static readonly DateOnly Today = VietnamTime.Today;

    private static Semester NewSemester(SemesterStatus status, DateOnly startDate, DateOnly endDate) => new()
    {
        SemesterId = Guid.NewGuid(),
        SemesterCode = "FA26",
        Name = "Fall 2026",
        StartDate = startDate,
        EndDate = endDate,
        Status = status,
        CreatedDay = DateTime.UtcNow,
        UpdatedDay = DateTime.UtcNow
    };

    private static Examination NewExamination(
        Guid semesterId, ExaminationStatus status, DateOnly startDate, DateOnly endDate) => new()
    {
        ExaminationId = Guid.NewGuid(),
        Name = "SWR PE",
        ExaminationType = ExaminationType.PE,
        StartDate = startDate,
        EndDate = endDate,
        Status = status,
        SemesterId = semesterId,
        CreatedDay = DateTime.UtcNow,
        UpdatedDay = DateTime.UtcNow
    };

    private static async Task<Guid> SeedGradingSessionAsync(TestDbContext db, DateOnly? deadline)
    {
        var gradingSession = new GradingSession
        {
            GradingSessionId = Guid.NewGuid(),
            Title = "Round 1",
            Type = GradingSessionType.Normal_Grading,
            CreatedDate = Today,
            UpdatedDate = Today,
            Deadline = deadline,
            NumberSubmissions = 1,
            ExaminationSessionId = Guid.NewGuid()
        };
        db.GradingSessions.Add(gradingSession);
        await db.SaveChangesAsync();
        return gradingSession.GradingSessionId;
    }

    private static Assignment NewAssignment(Guid gradingSessionId, AssignmentStatus status) => new()
    {
        AssignmentId = Guid.NewGuid(),
        GradingSessionId = gradingSessionId,
        SubmissionId = Guid.NewGuid(),
        StaffId = Guid.NewGuid(),
        Status = status,
        AssignedDate = DateTime.UtcNow,
        UpdatedDate = DateTime.UtcNow
    };

    [Fact]
    public async Task SemesterStartingToday_MovesUpcomingToActive()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var semester = NewSemester(SemesterStatus.Upcoming, Today, Today.AddDays(60));
        db.Semesters.Add(semester);
        await db.SaveChangesAsync();

        var result = await new StatusSyncService(db).SyncAsync();

        Assert.True(result.IsSuccess);
        Assert.Equal(SemesterStatus.Active, semester.Status);
        Assert.Equal(1, result.Data!.SemestersUpdated);
    }

    [Fact]
    public async Task SemesterPastItsEndDate_IsClosed()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var semester = NewSemester(SemesterStatus.Active, Today.AddDays(-60), Today.AddDays(-1));
        db.Semesters.Add(semester);
        await db.SaveChangesAsync();

        await new StatusSyncService(db).SyncAsync();

        Assert.Equal(SemesterStatus.Closed, semester.Status);
    }

    [Fact]
    public async Task SemesterBeforeItsStartDate_StaysUpcoming()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var semester = NewSemester(SemesterStatus.Upcoming, Today.AddDays(5), Today.AddDays(60));
        db.Semesters.Add(semester);
        await db.SaveChangesAsync();

        var result = await new StatusSyncService(db).SyncAsync();

        Assert.Equal(SemesterStatus.Upcoming, semester.Status);
        Assert.Equal(0, result.Data!.SemestersUpdated);
    }

    [Fact]
    public async Task ClosedSemester_IsNotMovedBackToActive()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var semester = NewSemester(SemesterStatus.Closed, Today.AddDays(-1), Today.AddDays(60));
        db.Semesters.Add(semester);
        await db.SaveChangesAsync();

        await new StatusSyncService(db).SyncAsync();

        Assert.Equal(SemesterStatus.Closed, semester.Status);
    }

    [Fact]
    public async Task ExaminationStartingToday_MovesDraftToOngoing()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examination = NewExamination(Guid.NewGuid(), ExaminationStatus.Draft, Today, Today.AddDays(5));
        db.Examinations.Add(examination);
        await db.SaveChangesAsync();

        var result = await new StatusSyncService(db).SyncAsync();

        Assert.Equal(ExaminationStatus.Ongoing, examination.Status);
        Assert.Equal(1, result.Data!.ExaminationsUpdated);
    }

    [Fact]
    public async Task ExaminationPastItsEndDate_IsClosed()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examination = NewExamination(
            Guid.NewGuid(), ExaminationStatus.Ongoing, Today.AddDays(-10), Today.AddDays(-1));
        db.Examinations.Add(examination);
        await db.SaveChangesAsync();

        await new StatusSyncService(db).SyncAsync();

        Assert.Equal(ExaminationStatus.Closed, examination.Status);
    }

    [Theory]
    [InlineData(ExaminationStatus.Completed)]
    [InlineData(ExaminationStatus.Cancelled)]
    public async Task FinishedExaminationPastItsEndDate_KeepsItsStatus(ExaminationStatus status)
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examination = NewExamination(Guid.NewGuid(), status, Today.AddDays(-10), Today.AddDays(-1));
        db.Examinations.Add(examination);
        await db.SaveChangesAsync();

        await new StatusSyncService(db).SyncAsync();

        Assert.Equal(status, examination.Status);
    }

    [Fact]
    public async Task AssignmentPastItsDeadline_BecomesOverdue()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var gradingSessionId = await SeedGradingSessionAsync(db, Today.AddDays(-1));
        var assignment = NewAssignment(gradingSessionId, AssignmentStatus.IN_PROGRESS);
        db.Assignments.Add(assignment);
        await db.SaveChangesAsync();

        var result = await new StatusSyncService(db).SyncAsync();

        Assert.Equal(AssignmentStatus.OVERDUE, assignment.Status);
        Assert.Equal(1, result.Data!.AssignmentsUpdated);
    }

    [Theory]
    [InlineData(AssignmentStatus.COMPLETED)]
    [InlineData(AssignmentStatus.GRADED)]
    public async Task FinishedAssignmentPastItsDeadline_KeepsItsStatus(AssignmentStatus status)
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var gradingSessionId = await SeedGradingSessionAsync(db, Today.AddDays(-1));
        var assignment = NewAssignment(gradingSessionId, status);
        db.Assignments.Add(assignment);
        await db.SaveChangesAsync();

        await new StatusSyncService(db).SyncAsync();

        Assert.Equal(status, assignment.Status);
    }

    [Fact]
    public async Task AssignmentWithFutureDeadline_StaysInProgress()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var gradingSessionId = await SeedGradingSessionAsync(db, Today.AddDays(3));
        var assignment = NewAssignment(gradingSessionId, AssignmentStatus.IN_PROGRESS);
        db.Assignments.Add(assignment);
        await db.SaveChangesAsync();

        var result = await new StatusSyncService(db).SyncAsync();

        Assert.Equal(AssignmentStatus.IN_PROGRESS, assignment.Status);
        Assert.Equal(0, result.Data!.AssignmentsUpdated);
    }

    [Fact]
    public async Task ExtendedDeadline_MovesOverdueAssignmentBackToInProgress()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var gradingSessionId = await SeedGradingSessionAsync(db, Today.AddDays(3));
        var assignment = NewAssignment(gradingSessionId, AssignmentStatus.OVERDUE);
        db.Assignments.Add(assignment);
        await db.SaveChangesAsync();

        await new StatusSyncService(db).SyncAsync();

        Assert.Equal(AssignmentStatus.IN_PROGRESS, assignment.Status);
    }

    [Fact]
    public async Task AssignmentWithoutDeadline_IsLeftAlone()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var gradingSessionId = await SeedGradingSessionAsync(db, null);
        var assignment = NewAssignment(gradingSessionId, AssignmentStatus.IN_PROGRESS);
        db.Assignments.Add(assignment);
        await db.SaveChangesAsync();

        await new StatusSyncService(db).SyncAsync();

        Assert.Equal(AssignmentStatus.IN_PROGRESS, assignment.Status);
        Assert.Empty(await db.Assignments.Where(a => a.Status == AssignmentStatus.OVERDUE).ToListAsync());
    }

    [Fact]
    public async Task AsOfDate_MovesSemesterToActiveOnSuppliedStartDate()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var start = Today.AddDays(10);
        var semester = NewSemester(SemesterStatus.Upcoming, start, Today.AddDays(40));
        db.Semesters.Add(semester);
        await db.SaveChangesAsync();

        var result = await new StatusSyncService(db).SyncAsync(asOfDate: start);

        Assert.True(result.IsSuccess);
        Assert.Equal(start, result.Data!.Today);
        Assert.Equal(SemesterStatus.Active, semester.Status);
        Assert.Equal(1, result.Data.SemestersUpdated);
    }

    [Fact]
    public async Task AsOfDate_MovesSemesterToClosedAfterSuppliedEndDate()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var end = Today.AddDays(30);
        var semester = NewSemester(SemesterStatus.Active, Today.AddDays(-10), end);
        db.Semesters.Add(semester);
        await db.SaveChangesAsync();

        await new StatusSyncService(db).SyncAsync(asOfDate: end.AddDays(1));

        Assert.Equal(SemesterStatus.Closed, semester.Status);
    }

    [Fact]
    public async Task AsOfDate_EarlierThanRealToday_LeavesSemesterUpcoming()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var start = Today.AddDays(-5);
        var semester = NewSemester(SemesterStatus.Upcoming, start, Today.AddDays(30));
        db.Semesters.Add(semester);
        await db.SaveChangesAsync();

        var result = await new StatusSyncService(db).SyncAsync(asOfDate: start.AddDays(-1));

        Assert.Equal(SemesterStatus.Upcoming, semester.Status);
        Assert.Equal(0, result.Data!.SemestersUpdated);
    }

    [Fact]
    public async Task AsOfDate_MovesExaminationToOngoingOnSuppliedStartDate()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var start = Today.AddDays(7);
        var examination = NewExamination(Guid.NewGuid(), ExaminationStatus.Draft, start, Today.AddDays(10));
        db.Examinations.Add(examination);
        await db.SaveChangesAsync();

        var result = await new StatusSyncService(db).SyncAsync(asOfDate: start);

        Assert.Equal(ExaminationStatus.Ongoing, examination.Status);
        Assert.Equal(1, result.Data!.ExaminationsUpdated);
    }

    [Fact]
    public async Task AsOfDate_MovesExaminationToClosedAfterSuppliedEndDate()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var end = Today.AddDays(10);
        var examination = NewExamination(
            Guid.NewGuid(), ExaminationStatus.Ongoing, Today.AddDays(7), end);
        db.Examinations.Add(examination);
        await db.SaveChangesAsync();

        var result = await new StatusSyncService(db).SyncAsync(asOfDate: end.AddDays(1));

        Assert.Equal(ExaminationStatus.Closed, examination.Status);
        Assert.Equal(1, result.Data!.ExaminationsUpdated);
    }

    [Fact]
    public async Task AsOfDate_MovesAssignmentBackToInProgressBeforeSuppliedDeadline()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var gradingSessionId = await SeedGradingSessionAsync(db, Today.AddDays(10));
        var assignment = NewAssignment(gradingSessionId, AssignmentStatus.OVERDUE);
        db.Assignments.Add(assignment);
        await db.SaveChangesAsync();

        var result = await new StatusSyncService(db).SyncAsync(asOfDate: Today.AddDays(5));

        Assert.Equal(AssignmentStatus.IN_PROGRESS, assignment.Status);
        Assert.Equal(1, result.Data!.AssignmentsUpdated);
    }

    [Fact]
    public async Task AsOfDate_MovesAssignmentToOverdueAfterSuppliedDeadline()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var deadline = Today.AddDays(10);
        var gradingSessionId = await SeedGradingSessionAsync(db, deadline);
        var assignment = NewAssignment(gradingSessionId, AssignmentStatus.IN_PROGRESS);
        db.Assignments.Add(assignment);
        await db.SaveChangesAsync();

        var result = await new StatusSyncService(db).SyncAsync(asOfDate: deadline.AddDays(1));

        Assert.Equal(AssignmentStatus.OVERDUE, assignment.Status);
        Assert.Equal(1, result.Data!.AssignmentsUpdated);
    }
}
