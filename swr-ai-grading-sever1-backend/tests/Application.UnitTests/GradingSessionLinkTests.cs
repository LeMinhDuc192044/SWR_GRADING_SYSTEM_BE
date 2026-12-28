using Application.Common.Interfaces;
using Application.Interfaces;
using Application.DTOs.GradingSession;
using Application.Services;
using Application.UnitTests.Helpers;
using Domain.Entities;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Application.UnitTests;

public class GradingSessionLinkTests
{
    private sealed class TestDbUnitOfWork : IUnitOfWork
    {
        private readonly TestDbContext _db;
        public TestDbUnitOfWork(TestDbContext db) => _db = db;
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => _db.SaveChangesAsync(ct);
    }

    private static readonly DateOnly FutureDeadline = DateOnly.FromDateTime(DateTime.Now).AddDays(7);

    private sealed record ExamSetup(Guid SemesterId, Guid ExaminationSessionId);

    private static ExamSetup SeedExam(TestDbContext db)
    {
        var semester = new Semester
        {
            SemesterId = Guid.NewGuid(),
            SemesterCode = "SU26",
            Name = "Summer 2026",
            StartDate = new DateOnly(2026, 5, 1),
            EndDate = new DateOnly(2026, 8, 31),
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow,
            Status = SemesterStatus.Active
        };

        var examination = new Examination
        {
            ExaminationId = Guid.NewGuid(),
            Name = "SWR Exam",
            ExaminationType = ExaminationType.ThreeW,
            StartDate = new DateOnly(2026, 6, 1),
            EndDate = new DateOnly(2026, 6, 1),
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow,
            Status = ExaminationStatus.Closed,
            SemesterId = semester.SemesterId
        };

        var session = new ExaminationSession
        {
            ExaminationSessionId = Guid.NewGuid(),
            ExaminationCode = "SWR-EX-01",
            StartDate = new DateOnly(2026, 6, 1),
            StartTime = new TimeOnly(8, 0),
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow,
            Status = ExaminationSessionStatus.ENDED,
            SemesterId = semester.SemesterId,
            ExaminationId = examination.ExaminationId
        };

        db.Semesters.Add(semester);
        db.Examinations.Add(examination);
        db.ExaminationSessions.Add(session);
        db.SaveChanges();

        return new ExamSetup(semester.SemesterId, session.ExaminationSessionId);
    }

    private static StudentSubmission CreateSubmission(Guid studentId, Guid examinationSessionId) => new()
    {
        SubmissionId = Guid.NewGuid(),
        StudentId = studentId,
        ExaminationSessionId = examinationSessionId,
        FileSubmissions = "submission/test.docx",
        Status = SubmissionStatus.Submitted,
        UploadedById = studentId,
        CreatedDate = DateTime.UtcNow,
        UpdatedDate = DateTime.UtcNow
    };

    private static GradingSession CreateGradingSession(
        Guid examinationSessionId,
        string title,
        GradingSessionType type) => new()
    {
        GradingSessionId = Guid.NewGuid(),
        ExaminationSessionId = examinationSessionId,
        Title = title,
        Type = type,
        CreatedDate = new DateOnly(2026, 12, 1),
        UpdatedDate = new DateOnly(2026, 12, 1),
        Deadline = new DateOnly(2026, 12, 20)
    };

    private static CreateGradingSessionRequest CreateRequest(
        string title,
        GradingSessionType type = GradingSessionType.Normal_Grading) => new()
    {
        Title = title,
        Type = type,
        Deadline = FutureDeadline
    };

    private static Domain.Entities.Application CreateApplication(
        Guid studentId, Guid submissionId, ApplicationStatus status) => new()
    {
        Id = Guid.NewGuid(),
        reason = "Appeal",
        Status = status,
        CreatedDay = DateTime.UtcNow,
        UpdatedDay = DateTime.UtcNow,
        StudentId = studentId,
        SubmissionId = submissionId
    };

    [Fact]
    public async Task CreateAsync_LinksEverySubmissionOfTheExaminationSessionAndSavesBothStatuses()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var exam = SeedExam(db);

        var student = new Student
        {
            Id = Guid.NewGuid(),
            StudentCode = "SE190001",
            FullName = "Le Van C",
            Email = "se190001@fpt.edu.vn",
            Major = "SE",
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };
        db.Students.Add(student);

        var submissions = new[]
        {
            CreateSubmission(student.Id, exam.ExaminationSessionId),
            CreateSubmission(student.Id, exam.ExaminationSessionId),
            // A paper of another examination session must not be linked.
            CreateSubmission(student.Id, Guid.NewGuid())
        };
        db.StudentSubmissions.AddRange(submissions);
        await db.SaveChangesAsync();

        var service = new GradingSessionService(db, new TestDbUnitOfWork(db));

        var result = await service.CreateAsync(
            exam.ExaminationSessionId,
            CreateRequest("Round 1"));

        Assert.True(result.IsSuccess, result.Error);

        var gradingSessionId = result.Data!.GradingSessionId;
        var links = await db.GradingSessionStudentSubmissions
            .Where(link => link.GradingSessionId == gradingSessionId)
            .ToListAsync();

        Assert.Equal(2, links.Count);
        Assert.All(links, link =>
        {
            Assert.Equal(GradingSessionType.Normal_Grading, link.GradingSessionType);
            Assert.Equal(SubmissionStatus.Grading, link.SubmissionStatus);
        });

        var linkedIds = links.Select(link => link.SubmissionId).ToHashSet();
        Assert.Equal(
            new[] { submissions[0].SubmissionId, submissions[1].SubmissionId }.ToHashSet(),
            linkedIds);

        var savedSubmissions = await db.StudentSubmissions
            .Where(s => linkedIds.Contains(s.SubmissionId))
            .ToListAsync();
        Assert.All(savedSubmissions, s => Assert.Equal(SubmissionStatus.Grading, s.Status));

        var untouched = await db.StudentSubmissions
            .FirstAsync(s => s.SubmissionId == submissions[2].SubmissionId);
        Assert.Equal(SubmissionStatus.Submitted, untouched.Status);
    }

    [Fact]
    public async Task CreateAsync_SubmissionInAnotherGradingSessionIsNotLinkedAgain()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var exam = SeedExam(db);

        var student = new Student
        {
            Id = Guid.NewGuid(),
            StudentCode = "SE190002",
            FullName = "Pham Thi D",
            Email = "se190002@fpt.edu.vn",
            Major = "SE",
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };
        db.Students.Add(student);

        var submissions = new[]
        {
            CreateSubmission(student.Id, exam.ExaminationSessionId),
            CreateSubmission(student.Id, exam.ExaminationSessionId)
        };
        db.StudentSubmissions.AddRange(submissions);

        // The first paper already belongs to another grading session.
        var firstSession = CreateGradingSession(
            exam.ExaminationSessionId,
            "Round 1",
            GradingSessionType.Normal_Grading);
        db.GradingSessions.Add(firstSession);
        db.GradingSessionStudentSubmissions.Add(new GradingSessionStudentSubmission
        {
            SubmissionId = submissions[0].SubmissionId,
            GradingSessionId = firstSession.GradingSessionId,
            GradingSessionType = GradingSessionType.Normal_Grading,
            SubmissionStatus = SubmissionStatus.Grading
        });
        await db.SaveChangesAsync();

        var service = new GradingSessionService(db, new TestDbUnitOfWork(db));

        var result = await service.CreateAsync(
            exam.ExaminationSessionId,
            CreateRequest("Round 2"));

        Assert.True(result.IsSuccess, result.Error);

        var links = await db.GradingSessionStudentSubmissions
            .Where(link => link.GradingSessionId == result.Data!.GradingSessionId)
            .ToListAsync();

        var link = Assert.Single(links);
        Assert.Equal(submissions[1].SubmissionId, link.SubmissionId);
        Assert.Equal(SubmissionStatus.Grading, link.SubmissionStatus);
    }

    [Fact]
    public async Task Counts_ComeFromTheLinkedPapersAndTheirAssignments()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var exam = SeedExam(db);

        var student = new Student
        {
            Id = Guid.NewGuid(),
            StudentCode = "SE190005",
            FullName = "Do Thi G",
            Email = "se190005@fpt.edu.vn",
            Major = "SE",
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };
        var monitor = new Staff
        {
            Id = Guid.NewGuid(),
            StaffCode = "MON07",
            FullName = "Monitor 7",
            Email = "mon07@fpt.edu.vn",
            Birthday = new DateOnly(1988, 1, 1),
            PasswordHash = "hash",
            Role = UserRole.Monitor,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };
        var submissions = new[]
        {
            CreateSubmission(student.Id, exam.ExaminationSessionId),
            CreateSubmission(student.Id, exam.ExaminationSessionId),
            CreateSubmission(student.Id, exam.ExaminationSessionId)
        };

        db.Students.Add(student);
        db.Staff.Add(monitor);
        db.StudentSubmissions.AddRange(submissions);
        await db.SaveChangesAsync();

        var service = new GradingSessionService(db, new TestDbUnitOfWork(db));

        var created = await service.CreateAsync(exam.ExaminationSessionId, CreateRequest("Round 1"));
        Assert.True(created.IsSuccess, created.Error);
        Assert.Equal(3, created.Data!.NumberSubmissions);
        Assert.Equal(3, created.Data.UnassignedSubmissions);

        // One linked paper gets an assignment of this grading session, so it is no longer unassigned.
        db.Assignments.Add(new Assignment
        {
            AssignmentId = Guid.NewGuid(),
            GradingSessionId = created.Data.GradingSessionId,
            SubmissionId = submissions[0].SubmissionId,
            StaffId = monitor.Id,
            Status = AssignmentStatus.IN_PROGRESS,
            AssignedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var reloaded = await service.GetByIdAsync(exam.ExaminationSessionId, created.Data.GradingSessionId);
        Assert.True(reloaded.IsSuccess, reloaded.Error);
        Assert.Equal(3, reloaded.Data!.NumberSubmissions);
        Assert.Equal(2, reloaded.Data.UnassignedSubmissions);
    }

    [Fact]
    public async Task CreateAsync_ExaminationSessionWithoutSubmissions_IsRejected()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var exam = SeedExam(db);

        var service = new GradingSessionService(db, new TestDbUnitOfWork(db));

        var created = await service.CreateAsync(exam.ExaminationSessionId, CreateRequest("Round 1"));

        Assert.False(created.IsSuccess);
        Assert.Equal("NO_SUBMISSION_IN_EXAMINATION_SESSION", created.ErrorCode);
        Assert.False(await db.GradingSessions.AnyAsync());
    }

    [Fact]
    public async Task DeleteAsync_RemovesTheLinkedPapersOfTheGradingSession()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var exam = SeedExam(db);

        var student = new Student
        {
            Id = Guid.NewGuid(),
            StudentCode = "SE190004",
            FullName = "Hoang Van F",
            Email = "se190004@fpt.edu.vn",
            Major = "SE",
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };
        db.Students.Add(student);
        db.StudentSubmissions.AddRange(
            CreateSubmission(student.Id, exam.ExaminationSessionId),
            CreateSubmission(student.Id, exam.ExaminationSessionId));
        await db.SaveChangesAsync();

        var service = new GradingSessionService(db, new TestDbUnitOfWork(db));

        var created = await service.CreateAsync(exam.ExaminationSessionId, CreateRequest("Round 1"));
        Assert.True(created.IsSuccess, created.Error);

        var gradingSessionId = created.Data!.GradingSessionId;
        Assert.Equal(2, await db.GradingSessionStudentSubmissions
            .CountAsync(link => link.GradingSessionId == gradingSessionId));

        var deleted = await service.DeleteAsync(exam.ExaminationSessionId, gradingSessionId);
        Assert.True(deleted.IsSuccess, deleted.Error);

        Assert.False(await db.GradingSessions.AnyAsync(s => s.GradingSessionId == gradingSessionId));
        Assert.False(await db.GradingSessionStudentSubmissions
            .AnyAsync(link => link.GradingSessionId == gradingSessionId));
    }

    [Fact]
    public async Task CreateAsync_ReGradeSessionLinksOnlySubmissionsWithApprovedApplication()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var exam = SeedExam(db);

        var student = new Student
        {
            Id = Guid.NewGuid(),
            StudentCode = "SE190006",
            FullName = "Hoang Van F",
            Email = "se190006@fpt.edu.vn",
            Major = "SE",
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };
        db.Students.Add(student);

        var submissions = new[]
        {
            CreateSubmission(student.Id, exam.ExaminationSessionId),
            CreateSubmission(student.Id, exam.ExaminationSessionId),
            CreateSubmission(student.Id, exam.ExaminationSessionId)
        };
        db.StudentSubmissions.AddRange(submissions);

        // Only the first paper has an approved appeal; the other two appeals are not approved.
        db.Applications.AddRange(
            CreateApplication(student.Id, submissions[0].SubmissionId, ApplicationStatus.APPROVED),
            CreateApplication(student.Id, submissions[1].SubmissionId, ApplicationStatus.PENDING),
            CreateApplication(student.Id, submissions[2].SubmissionId, ApplicationStatus.REJECTED));
        await db.SaveChangesAsync();

        var service = new GradingSessionService(db, new TestDbUnitOfWork(db));

        var result = await service.CreateAsync(
            exam.ExaminationSessionId,
            CreateRequest("Re-grade", GradingSessionType.ReGrade));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(1, result.Data!.NumberSubmissions);

        var links = await db.GradingSessionStudentSubmissions
            .Where(link => link.GradingSessionId == result.Data.GradingSessionId)
            .ToListAsync();
        var link = Assert.Single(links);
        Assert.Equal(submissions[0].SubmissionId, link.SubmissionId);
        Assert.Equal(SubmissionStatus.ReGrade, link.SubmissionStatus);

        var saved = await db.StudentSubmissions.ToListAsync();
        Assert.Equal(SubmissionStatus.ReGrade,
            saved.Single(s => s.SubmissionId == submissions[0].SubmissionId).Status);
        Assert.Equal(SubmissionStatus.Submitted,
            saved.Single(s => s.SubmissionId == submissions[1].SubmissionId).Status);
        Assert.Equal(SubmissionStatus.Submitted,
            saved.Single(s => s.SubmissionId == submissions[2].SubmissionId).Status);
    }

    [Fact]
    public async Task CreateAsync_ReGradeSessionLinksPapersFromAnotherSessionButOnlyOnce()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var exam = SeedExam(db);

        var student = new Student
        {
            Id = Guid.NewGuid(),
            StudentCode = "SE190003",
            FullName = "Do Van E",
            Email = "se190003@fpt.edu.vn",
            Major = "SE",
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };
        db.Students.Add(student);

        var submissions = new[]
        {
            CreateSubmission(student.Id, exam.ExaminationSessionId),
            CreateSubmission(student.Id, exam.ExaminationSessionId)
        };
        db.StudentSubmissions.AddRange(submissions);

        var firstSession = CreateGradingSession(
            exam.ExaminationSessionId,
            "Round 1",
            GradingSessionType.Normal_Grading);
        db.GradingSessions.Add(firstSession);

        foreach (var submission in submissions)
        {
            submission.Status = SubmissionStatus.Final;
            db.GradingSessionStudentSubmissions.Add(new GradingSessionStudentSubmission
            {
                SubmissionId = submission.SubmissionId,
                GradingSessionId = firstSession.GradingSessionId,
                GradingSessionType = GradingSessionType.Normal_Grading,
                SubmissionStatus = SubmissionStatus.Final
            });
            db.Applications.Add(new Domain.Entities.Application
            {
                Id = Guid.NewGuid(),
                reason = "Appeal",
                Status = ApplicationStatus.APPROVED,
                CreatedDay = DateTime.UtcNow,
                UpdatedDay = DateTime.UtcNow,
                StudentId = student.Id,
                SubmissionId = submission.SubmissionId
            });
        }

        await db.SaveChangesAsync();

        var service = new GradingSessionService(db, new TestDbUnitOfWork(db));

        var reGrade = await service.CreateAsync(
            exam.ExaminationSessionId,
            CreateRequest("Re-grade", GradingSessionType.ReGrade));

        Assert.True(reGrade.IsSuccess, reGrade.Error);

        var links = await db.GradingSessionStudentSubmissions
            .Where(link => link.GradingSessionId == reGrade.Data!.GradingSessionId)
            .ToListAsync();

        Assert.Equal(2, links.Count);
        Assert.All(links, link =>
        {
            Assert.Equal(GradingSessionType.ReGrade, link.GradingSessionType);
            Assert.Equal(SubmissionStatus.ReGrade, link.SubmissionStatus);
        });

        var savedSubmissions = await db.StudentSubmissions.ToListAsync();
        Assert.All(savedSubmissions, s => Assert.Equal(SubmissionStatus.ReGrade, s.Status));

        // A second re-grade session cannot take the same papers again, so it is refused as empty.
        var secondReGrade = await service.CreateAsync(
            exam.ExaminationSessionId,
            CreateRequest("Re-grade again", GradingSessionType.ReGrade));

        Assert.False(secondReGrade.IsSuccess);
        Assert.Equal("NO_SUBMISSION_IN_EXAMINATION_SESSION", secondReGrade.ErrorCode);
        Assert.Equal(2, await db.GradingSessions.CountAsync());
    }
}
