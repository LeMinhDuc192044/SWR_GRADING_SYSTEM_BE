using Application.Common;
using Application.Common.Interfaces;
using Application.Interfaces;
using Application.Services;
using Application.UnitTests.Helpers;
using Domain.Entities;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Application.UnitTests;

public class GradingSessionUnassignedTests
{
    private sealed class TestDbUnitOfWork : IUnitOfWork
    {
        private readonly TestDbContext _db;
        public TestDbUnitOfWork(TestDbContext db) => _db = db;
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => _db.SaveChangesAsync(ct);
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
        GradingSessionType type = GradingSessionType.Normal_Grading) => new()
    {
        GradingSessionId = Guid.NewGuid(),
        ExaminationSessionId = examinationSessionId,
        Title = title,
        Type = type,
        CreatedDate = new DateOnly(2026, 12, 1),
        UpdatedDate = new DateOnly(2026, 12, 1),
        Deadline = new DateOnly(2026, 12, 20)
    };

    private static Domain.Entities.Application CreateApprovedApplication(Guid studentId, Guid submissionId) => new()
    {
        Id = Guid.NewGuid(),
        reason = "Appeal",
        Status = ApplicationStatus.APPROVED,
        CreatedDay = DateTime.UtcNow,
        UpdatedDay = DateTime.UtcNow,
        StudentId = studentId,
        SubmissionId = submissionId
    };

    private static GradingSessionStudentSubmission Link(
        GradingSession gradingSession,
        StudentSubmission submission) => new()
    {
        SubmissionId = submission.SubmissionId,
        GradingSessionId = gradingSession.GradingSessionId,
        GradingSessionType = gradingSession.Type,
        SubmissionStatus = submission.Status
    };

    private static Assignment CreateAssignment(Guid gradingSessionId, Guid submissionId) => new()
    {
        AssignmentId = Guid.NewGuid(),
        GradingSessionId = gradingSessionId,
        SubmissionId = submissionId,
        StaffId = Guid.NewGuid(),
        Status = AssignmentStatus.IN_PROGRESS,
        AssignedDate = DateTime.UtcNow,
        UpdatedDate = DateTime.UtcNow
    };

    [Fact]
    public async Task GetAllAsync_CountsSubmissionsNotAssignedInEachGradingSession()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());

        var student = new Student
        {
            Id = Guid.NewGuid(),
            StudentCode = "SE180001",
            FullName = "Nguyen Van A",
            Email = "se180001@fpt.edu.vn",
            Major = "SE",
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var examinationSessionId = Guid.NewGuid();
        var otherExaminationSessionId = Guid.NewGuid();

        // Three submissions in the first examination session, one in the second.
        var submissions = new[]
        {
            CreateSubmission(student.Id, examinationSessionId),
            CreateSubmission(student.Id, examinationSessionId),
            CreateSubmission(student.Id, examinationSessionId),
            CreateSubmission(student.Id, otherExaminationSessionId)
        };

        // Partly assigned, a session with no linked paper, and fully assigned.
        var partlyAssigned = CreateGradingSession(examinationSessionId, "Partly assigned");
        var untouched = CreateGradingSession(examinationSessionId, "Untouched");
        var complete = CreateGradingSession(otherExaminationSessionId, "Complete");

        db.Students.Add(student);
        db.StudentSubmissions.AddRange(submissions);
        db.GradingSessions.AddRange(partlyAssigned, untouched, complete);
        // The link table says which papers a session covers.
        db.GradingSessionStudentSubmissions.AddRange(
            Link(partlyAssigned, submissions[0]),
            Link(partlyAssigned, submissions[1]),
            Link(partlyAssigned, submissions[2]),
            Link(complete, submissions[3]));
        db.Assignments.AddRange(
            new Assignment
            {
                AssignmentId = Guid.NewGuid(),
                GradingSessionId = partlyAssigned.GradingSessionId,
                SubmissionId = submissions[0].SubmissionId,
                StaffId = Guid.NewGuid(),
                Status = AssignmentStatus.IN_PROGRESS,
                AssignedDate = DateTime.UtcNow,
                UpdatedDate = DateTime.UtcNow
            },
            new Assignment
            {
                AssignmentId = Guid.NewGuid(),
                GradingSessionId = complete.GradingSessionId,
                SubmissionId = submissions[3].SubmissionId,
                StaffId = Guid.NewGuid(),
                Status = AssignmentStatus.IN_PROGRESS,
                AssignedDate = DateTime.UtcNow,
                UpdatedDate = DateTime.UtcNow
            });
        await db.SaveChangesAsync();

        var service = new GradingSessionService(db, new TestDbUnitOfWork(db));

        var page = await service.GetAllAsync(new PagedRequest { Page = 1, PageSize = 10 });

        Assert.Equal(3, page.TotalCount);
        var byId = page.Items.ToDictionary(s => s.GradingSessionId);
        // Three linked papers, one of them assigned, so two are still unassigned.
        Assert.Equal(3, byId[partlyAssigned.GradingSessionId].NumberSubmissions);
        Assert.Equal(2, byId[partlyAssigned.GradingSessionId].UnassignedSubmissions);
        // A session with no linked paper counts nothing.
        Assert.Equal(0, byId[untouched.GradingSessionId].NumberSubmissions);
        Assert.Equal(0, byId[untouched.GradingSessionId].UnassignedSubmissions);
        // Its only paper is already assigned.
        Assert.Equal(1, byId[complete.GradingSessionId].NumberSubmissions);
        Assert.Equal(0, byId[complete.GradingSessionId].UnassignedSubmissions);
    }

    [Fact]
    public async Task GetAllAsync_PapersInAnotherGradingSessionAreOnlyUnassignedForAReGradeSession()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());

        var student = new Student
        {
            Id = Guid.NewGuid(),
            StudentCode = "SE180002",
            FullName = "Tran Thi B",
            Email = "se180002@fpt.edu.vn",
            Major = "SE",
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var examinationSessionId = Guid.NewGuid();

        var submissions = new[]
        {
            CreateSubmission(student.Id, examinationSessionId),
            CreateSubmission(student.Id, examinationSessionId),
            CreateSubmission(student.Id, examinationSessionId)
        };

        var normal = CreateGradingSession(examinationSessionId, "Round 1");
        var reGrade = CreateGradingSession(examinationSessionId, "Round 2", GradingSessionType.ReGrade);

        db.Students.Add(student);
        db.StudentSubmissions.AddRange(submissions);
        db.GradingSessions.AddRange(normal, reGrade);
        // The normal session covers all three papers; the re-grade session covers two of them.
        db.GradingSessionStudentSubmissions.AddRange(
            Link(normal, submissions[0]),
            Link(normal, submissions[1]),
            Link(normal, submissions[2]),
            Link(reGrade, submissions[0]),
            Link(reGrade, submissions[1]));
        // Two of the three papers were appealed successfully; the third one cannot be re-graded.
        db.Applications.AddRange(
            CreateApprovedApplication(student.Id, submissions[0].SubmissionId),
            CreateApprovedApplication(student.Id, submissions[1].SubmissionId));
        db.Assignments.AddRange(
            CreateAssignment(normal.GradingSessionId, submissions[0].SubmissionId),
            CreateAssignment(reGrade.GradingSessionId, submissions[1].SubmissionId));
        await db.SaveChangesAsync();

        var service = new GradingSessionService(db, new TestDbUnitOfWork(db));

        var page = await service.GetAllAsync(new PagedRequest { Page = 1, PageSize = 10 });
        var byId = page.Items.ToDictionary(s => s.GradingSessionId);

        // The normal session covers three papers, but only one of them has an assignment.
        Assert.Equal(3, byId[normal.GradingSessionId].NumberSubmissions);
        Assert.Equal(2, byId[normal.GradingSessionId].UnassignedSubmissions);

        // A re-grade session covers only the two approved appeals.
        Assert.Equal(2, byId[reGrade.GradingSessionId].NumberSubmissions);

        // One of those two papers already has an assignment in the re-grade session.
        Assert.Equal(1, byId[reGrade.GradingSessionId].UnassignedSubmissions);
    }
}
