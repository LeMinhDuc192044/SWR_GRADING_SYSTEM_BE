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

    private static GradingSession CreateGradingSession(Guid examinationSessionId, string title) => new()
    {
        GradingSessionId = Guid.NewGuid(),
        ExaminationSessionId = examinationSessionId,
        Title = title,
        Type = GradingSessionType.Normal_Grading,
        CreatedDate = new DateOnly(2026, 12, 1),
        UpdatedDate = new DateOnly(2026, 12, 1),
        Deadline = new DateOnly(2026, 12, 20)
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

        // Partly assigned, completely unassigned, and fully assigned.
        var partlyAssigned = CreateGradingSession(examinationSessionId, "Partly assigned");
        var untouched = CreateGradingSession(examinationSessionId, "Untouched");
        var complete = CreateGradingSession(otherExaminationSessionId, "Complete");

        db.Students.Add(student);
        db.StudentSubmissions.AddRange(submissions);
        db.GradingSessions.AddRange(partlyAssigned, untouched, complete);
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
        Assert.Equal(2, byId[partlyAssigned.GradingSessionId].UnassignedSubmissions);
        Assert.Equal(3, byId[untouched.GradingSessionId].UnassignedSubmissions);
        Assert.Equal(0, byId[complete.GradingSessionId].UnassignedSubmissions);

        // The stored total is untouched by the new field.
        Assert.All(page.Items, s => Assert.Equal(0, s.NumberSubmissions));
    }
}
