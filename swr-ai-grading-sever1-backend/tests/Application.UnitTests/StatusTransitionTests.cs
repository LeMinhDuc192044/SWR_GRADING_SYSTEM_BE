using System.Linq.Expressions;
using Application.Common;
using Application.Common.Interfaces;
using Application.DTOs.Examinations;
using Application.DTOs.PaperSets;
using Application.DTOs.Semesters;
using Application.Interfaces;
using Application.Services;
using Application.UnitTests.Helpers;
using Domain.Entities;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace Application.UnitTests;

/// <summary>
/// A status may only move forward in its workflow (Upcoming -> Active -> Closed, Draft -> Ongoing ->
/// Closed -> Completed, ...): an update that would take an entity back to an earlier status is
/// rejected with INVALID_STATUS_TRANSITION and leaves the stored status untouched.
/// </summary>
public class StatusTransitionTests
{
    private const string TransitionCode = "INVALID_STATUS_TRANSITION";

    private sealed class TestDbUnitOfWork : IUnitOfWork
    {
        private readonly TestDbContext _db;
        public TestDbUnitOfWork(TestDbContext db) => _db = db;
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => _db.SaveChangesAsync(ct);
    }

    private static Mock<IUnitOfWork> CreateUnitOfWork()
    {
        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        return unitOfWork;
    }

    // The forward-only rule reads the enum values, so every linear status enum must stay declared in
    // workflow order. AssignmentStatus and PaperSetStatus are not linear and are covered below.
    [Fact]
    public void LinearStatusEnums_AreDeclaredInWorkflowOrder()
    {
        Assert.True(StatusTransition.IsForward(SemesterStatus.Upcoming, SemesterStatus.Closed));
        Assert.False(StatusTransition.IsForward(SemesterStatus.Closed, SemesterStatus.Upcoming));

        Assert.True(StatusTransition.IsForward(ExaminationStatus.Draft, ExaminationStatus.Completed));
        Assert.False(StatusTransition.IsForward(ExaminationStatus.Closed, ExaminationStatus.Ongoing));

        Assert.True(StatusTransition.IsForward(ExaminationSessionStatus.SETUP, ExaminationSessionStatus.ENDED));
        Assert.False(StatusTransition.IsForward(ExaminationSessionStatus.ENDED, ExaminationSessionStatus.STARTED));

        Assert.True(StatusTransition.IsForward(ApplicationStatus.PENDING, ApplicationStatus.COMPLETED));
        Assert.False(StatusTransition.IsForward(ApplicationStatus.COMPLETED, ApplicationStatus.PENDING));

        Assert.True(StatusTransition.IsForward(SubmissionStatus.Submitted, SubmissionStatus.Final));
        Assert.False(StatusTransition.IsForward(SubmissionStatus.Final, SubmissionStatus.Submitted));
    }

    // OVERDUE is a side state of an assignment and Archived/Failed are side states of a paper set,
    // so those two enums move through explicit allowed transitions instead of the enum order.
    [Fact]
    public void NonLinearStatusEnums_OnlyAllowExplicitTransitions()
    {
        Assert.True(StatusTransition.IsAllowed(AssignmentStatus.IN_PROGRESS, AssignmentStatus.COMPLETED));
        Assert.True(StatusTransition.IsAllowed(AssignmentStatus.COMPLETED, AssignmentStatus.GRADED));
        Assert.True(StatusTransition.IsAllowed(AssignmentStatus.IN_PROGRESS, AssignmentStatus.OVERDUE));
        Assert.True(StatusTransition.IsAllowed(AssignmentStatus.OVERDUE, AssignmentStatus.COMPLETED));
        Assert.True(StatusTransition.IsAllowed(AssignmentStatus.GRADED, AssignmentStatus.GRADED));
        Assert.False(StatusTransition.IsAllowed(AssignmentStatus.IN_PROGRESS, AssignmentStatus.GRADED));
        Assert.False(StatusTransition.IsAllowed(AssignmentStatus.COMPLETED, AssignmentStatus.OVERDUE));
        Assert.False(StatusTransition.IsAllowed(AssignmentStatus.GRADED, AssignmentStatus.OVERDUE));
        Assert.False(StatusTransition.IsAllowed(AssignmentStatus.GRADED, AssignmentStatus.IN_PROGRESS));

        Assert.True(StatusTransition.IsAllowed(PaperSetStatus.Processing, PaperSetStatus.Ready));
        Assert.True(StatusTransition.IsAllowed(PaperSetStatus.Processing, PaperSetStatus.Failed));
        Assert.True(StatusTransition.IsAllowed(PaperSetStatus.Ready, PaperSetStatus.Used));
        Assert.True(StatusTransition.IsAllowed(PaperSetStatus.Failed, PaperSetStatus.Ready));
        Assert.True(StatusTransition.IsAllowed(PaperSetStatus.Used, PaperSetStatus.Archived));
        Assert.True(StatusTransition.IsAllowed(PaperSetStatus.Archived, PaperSetStatus.Archived));
        Assert.False(StatusTransition.IsAllowed(PaperSetStatus.Processing, PaperSetStatus.Used));
        Assert.False(StatusTransition.IsAllowed(PaperSetStatus.Used, PaperSetStatus.Ready));
        Assert.False(StatusTransition.IsAllowed(PaperSetStatus.Archived, PaperSetStatus.Ready));
    }

    private static Semester CreateSemester(SemesterStatus status) => new()
    {
        SemesterId = Guid.NewGuid(),
        SemesterCode = "FA26",
        Name = "Fall 2026",
        StartDate = new DateOnly(2026, 9, 1),
        EndDate = new DateOnly(2026, 12, 31),
        Status = status,
        CreatedDay = DateTime.UtcNow,
        UpdatedDay = DateTime.UtcNow
    };

    private static SemesterService CreateSemesterService(TestDbContext db, Semester semester)
    {
        var repository = new Mock<ISemesterRepository>();
        repository.Setup(r => r.GetByIdAsync(semester.SemesterId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(semester);
        repository.Setup(r => r.IsDateRangeOverlappingAsync(
                It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        repository.Setup(r => r.IsCodeExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        return new SemesterService(
            repository.Object,
            Mock.Of<IExaminationRepository>(),
            Mock.Of<IPaperSetRepository>(),
            Mock.Of<IUserRepository>(),
            db,
            CreateUnitOfWork().Object,
            Mock.Of<ISupabaseStorage>());
    }

    [Fact]
    public async Task UpdateAsync_ActiveToClosed_IsAllowed()
    {
        var semester = CreateSemester(SemesterStatus.Active);
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());

        var result = await CreateSemesterService(db, semester)
            .UpdateAsync(semester.SemesterId, new UpdateSemesterRequest { Status = SemesterStatus.Closed });

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.Error}");
        Assert.Equal(SemesterStatus.Closed, semester.Status);
    }

    [Fact]
    public async Task UpdateAsync_ClosedBackToActive_IsRejected()
    {
        var semester = CreateSemester(SemesterStatus.Closed);
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());

        var result = await CreateSemesterService(db, semester)
            .UpdateAsync(semester.SemesterId, new UpdateSemesterRequest { Status = SemesterStatus.Active });

        Assert.False(result.IsSuccess);
        Assert.Equal(TransitionCode, result.ErrorCode);
        Assert.Equal(SemesterStatus.Closed, semester.Status);
    }

    [Fact]
    public async Task UpdateStatusAsync_UpcomingToActive_IsAllowed()
    {
        var semester = CreateSemester(SemesterStatus.Upcoming);
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());

        var result = await CreateSemesterService(db, semester)
            .UpdateStatusAsync(semester.SemesterId, new UpdateSemesterStatusRequest { Status = SemesterStatus.Active });

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.Error}");
        Assert.Equal(SemesterStatus.Active, semester.Status);
    }

    [Fact]
    public async Task UpdateStatusAsync_ClosedBackToUpcoming_IsRejected()
    {
        var semester = CreateSemester(SemesterStatus.Closed);
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());

        var result = await CreateSemesterService(db, semester)
            .UpdateStatusAsync(semester.SemesterId, new UpdateSemesterStatusRequest { Status = SemesterStatus.Upcoming });

        Assert.False(result.IsSuccess);
        Assert.Equal(TransitionCode, result.ErrorCode);
        Assert.Equal(SemesterStatus.Closed, semester.Status);
    }

    private static (ExaminationService Service, Examination Examination) CreateExaminationService(
        TestDbContext db, ExaminationStatus status)
    {
        var semester = CreateSemester(SemesterStatus.Active);
        var examination = new Examination
        {
            ExaminationId = Guid.NewGuid(),
            Name = "SWR PE",
            ExaminationType = ExaminationType.PE,
            StartDate = new DateOnly(2026, 11, 1),
            EndDate = new DateOnly(2026, 11, 10),
            Status = status,
            SemesterId = semester.SemesterId,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var repository = new Mock<IExaminationRepository>();
        repository.Setup(r => r.GetByIdAsync(examination.ExaminationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(examination);

        var semesterRepository = new Mock<ISemesterRepository>();
        semesterRepository.Setup(r => r.GetByIdAsync(semester.SemesterId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(semester);

        var paperSetRepository = new Mock<IPaperSetRepository>();
        paperSetRepository.Setup(r => r.FindAsync(
                It.IsAny<Expression<Func<PaperSet, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var service = new ExaminationService(
            repository.Object,
            semesterRepository.Object,
            paperSetRepository.Object,
            CreateUnitOfWork().Object,
            db);

        return (service, examination);
    }

    [Fact]
    public async Task ExaminationUpdate_ClosedBackToDraft_IsRejected()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (service, examination) = CreateExaminationService(db, ExaminationStatus.Closed);

        var result = await service.UpdateAsync(
            examination.ExaminationId, new UpdateExaminationRequest { Status = ExaminationStatus.Draft });

        Assert.False(result.IsSuccess);
        Assert.Equal(TransitionCode, result.ErrorCode);
        Assert.Equal(ExaminationStatus.Closed, examination.Status);
    }

    [Fact]
    public async Task ExaminationUpdate_DraftToOngoing_IsAllowed()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (service, examination) = CreateExaminationService(db, ExaminationStatus.Draft);

        var result = await service.UpdateAsync(
            examination.ExaminationId, new UpdateExaminationRequest { Status = ExaminationStatus.Ongoing });

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.Error}");
        Assert.Equal(ExaminationStatus.Ongoing, examination.Status);
    }

    // Seeds one semester, one examination and one session inside it.
    private static async Task<(Guid ExaminationId, Guid SessionId)> SeedSessionAsync(
        TestDbContext db, ExaminationSessionStatus status)
    {
        var semester = CreateSemester(SemesterStatus.Active);
        var examination = new Examination
        {
            ExaminationId = Guid.NewGuid(),
            Name = "SWR PE",
            ExaminationType = ExaminationType.PE,
            StartDate = new DateOnly(2026, 11, 1),
            EndDate = new DateOnly(2026, 11, 10),
            Status = ExaminationStatus.Ongoing,
            SemesterId = semester.SemesterId,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };
        var session = new ExaminationSession
        {
            ExaminationSessionId = Guid.NewGuid(),
            ExaminationCode = "ROOM_101",
            StartDate = new DateOnly(2026, 11, 2),
            StartTime = new TimeOnly(8, 0),
            Status = status,
            SemesterId = semester.SemesterId,
            ExaminationId = examination.ExaminationId,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        db.Semesters.Add(semester);
        db.Examinations.Add(examination);
        db.ExaminationSessions.Add(session);
        await db.SaveChangesAsync();

        return (examination.ExaminationId, session.ExaminationSessionId);
    }

    [Fact]
    public async Task ExaminationSessionUpdate_StartedBackToSetup_IsRejected()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (examinationId, sessionId) = await SeedSessionAsync(db, ExaminationSessionStatus.STARTED);

        var result = await new ExaminationSessionService(db, new TestDbUnitOfWork(db), Mock.Of<IStudentCodeExcelReader>())
            .UpdateAsync(examinationId, sessionId, new UpdateExaminationSessionRequest { Status = ExaminationSessionStatus.SETUP });

        Assert.False(result.IsSuccess);
        Assert.Equal(TransitionCode, result.ErrorCode);
        var stored = await db.ExaminationSessions.SingleAsync(s => s.ExaminationSessionId == sessionId);
        Assert.Equal(ExaminationSessionStatus.STARTED, stored.Status);
    }

    [Fact]
    public async Task ExaminationSessionUpdate_SetupToStarted_IsAllowed()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (examinationId, sessionId) = await SeedSessionAsync(db, ExaminationSessionStatus.SETUP);

        var result = await new ExaminationSessionService(db, new TestDbUnitOfWork(db), Mock.Of<IStudentCodeExcelReader>())
            .UpdateAsync(examinationId, sessionId, new UpdateExaminationSessionRequest { Status = ExaminationSessionStatus.STARTED });

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.Error}");
        var stored = await db.ExaminationSessions.SingleAsync(s => s.ExaminationSessionId == sessionId);
        Assert.Equal(ExaminationSessionStatus.STARTED, stored.Status);
    }

    private static (PaperSetService Service, PaperSet PaperSet) CreatePaperSetService(
        TestDbContext db, PaperSetStatus status)
    {
        var paperSet = new PaperSet
        {
            PaperSetId = Guid.NewGuid(),
            PaperSetCode = "PS000001",
            Description = "SWR PE",
            TotalQuestions = 2,
            FileType = PaperSetFileType.AnswerTemplate,
            Status = status,
            CreatedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow
        };

        var repository = new Mock<IPaperSetRepository>();
        repository.Setup(r => r.GetByIdAsync(paperSet.PaperSetId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(paperSet);

        var service = new PaperSetService(
            repository.Object,
            Mock.Of<IExaminationRepository>(),
            Mock.Of<ISupabaseStorage>(),
            CreateUnitOfWork().Object,
            Mock.Of<IUserRepository>(),
            db);

        return (service, paperSet);
    }

    [Fact]
    public async Task PaperSetUpdate_UsedBackToReady_IsRejected()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (service, paperSet) = CreatePaperSetService(db, PaperSetStatus.Used);

        var result = await service.UpdateAsync(
            paperSet.PaperSetId, new UpdatePaperSetRequest { Status = PaperSetStatus.Ready });

        Assert.False(result.IsSuccess);
        Assert.Equal(TransitionCode, result.ErrorCode);
        Assert.Equal(PaperSetStatus.Used, paperSet.Status);
    }

    [Fact]
    public async Task PaperSetUpdate_ProcessingToUsed_IsRejected()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (service, paperSet) = CreatePaperSetService(db, PaperSetStatus.Processing);

        // A paper set has to be ready before it can be used; skipping ahead is not allowed.
        var result = await service.UpdateAsync(
            paperSet.PaperSetId, new UpdatePaperSetRequest { Status = PaperSetStatus.Used });

        Assert.False(result.IsSuccess);
        Assert.Equal(TransitionCode, result.ErrorCode);
        Assert.Equal(PaperSetStatus.Processing, paperSet.Status);
    }

    [Fact]
    public async Task PaperSetUpdate_FailedBackToReady_IsAllowed()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (service, paperSet) = CreatePaperSetService(db, PaperSetStatus.Failed);

        var result = await service.UpdateAsync(
            paperSet.PaperSetId, new UpdatePaperSetRequest { Status = PaperSetStatus.Ready });

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.Error}");
        Assert.Equal(PaperSetStatus.Ready, paperSet.Status);
    }

    [Fact]
    public async Task PaperSetUpdate_UsedToArchived_IsAllowed()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (service, paperSet) = CreatePaperSetService(db, PaperSetStatus.Used);

        var result = await service.UpdateAsync(
            paperSet.PaperSetId, new UpdatePaperSetRequest { Status = PaperSetStatus.Archived });

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.Error}");
        Assert.Equal(PaperSetStatus.Archived, paperSet.Status);
    }
}
