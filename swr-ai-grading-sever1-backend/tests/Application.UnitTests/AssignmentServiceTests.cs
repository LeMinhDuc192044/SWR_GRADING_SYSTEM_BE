using Application.Common;
using Application.DTOs.Assignments;
using Application.Interfaces;
using Application.Services;
using Application.UnitTests.Helpers;
using Domain.Entities;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Application.UnitTests;

public class AssignmentServiceTests
{
    private sealed class TestDbUnitOfWork : IUnitOfWork
    {
        private readonly TestDbContext _db;
        public TestDbUnitOfWork(TestDbContext db) => _db = db;
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => _db.SaveChangesAsync(ct);
    }

    private static async Task<(
        Guid SessionRound1Id,
        Guid SessionRegradeId,
        Guid Monitor1Id,
        Guid Monitor2Id,
        Guid Monitor3Id,
        Guid Sub1Id,
        Guid Sub2Id)> SeedScenarioAsync(TestDbContext db)
    {
        var semester = new Semester
        {
            SemesterId = Guid.NewGuid(),
            SemesterCode = "FA26",
            Name = "Fall 2026",
            StartDate = new DateOnly(2026, 9, 1),
            EndDate = new DateOnly(2026, 12, 31),
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow,
            Status = SemesterStatus.Active
        };
        var monitor1 = CreateMonitor("MON01", "Monitor One");
        var monitor2 = CreateMonitor("MON02", "Monitor Two");
        var monitor3 = CreateMonitor("MON03", "Monitor Three");
        var examiner = new Staff
        {
            Id = Guid.NewGuid(),
            StaffCode = "EX01",
            FullName = "Examiner",
            Email = "ex01@fpt.edu.vn",
            Birthday = new DateOnly(1990, 1, 1),
            PasswordHash = "hash",
            Role = UserRole.Examiner,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };
        var sv1 = CreateStudent("SE180001", "Student One");
        var sv2 = CreateStudent("SE180002", "Student Two");

        var exam = new Examination
        {
            ExaminationId = Guid.NewGuid(),
            Name = "SWR PE",
            ExaminationType = ExaminationType.PE,
            StartDate = new DateOnly(2026, 11, 1),
            EndDate = new DateOnly(2026, 11, 5),
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow,
            Status = ExaminationStatus.Ongoing,
            SemesterId = semester.SemesterId
        };
        var examSession = new ExaminationSession
        {
            ExaminationSessionId = Guid.NewGuid(),
            ExaminationCode = "ROOM_101",
            StartDate = new DateOnly(2026, 11, 1),
            StartTime = new TimeOnly(8, 0),
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow,
            Status = ExaminationSessionStatus.STARTED,
            SemesterId = semester.SemesterId,
            ExaminationId = exam.ExaminationId
        };

        var round1 = new GradingSession
        {
            GradingSessionId = Guid.NewGuid(),
            ExaminationSessionId = examSession.ExaminationSessionId,
            Title = "Cham dot 1",
            Type = GradingSessionType.Normal_Grading,
            CreatedDate = new DateOnly(2026, 11, 2),
            UpdatedDate = new DateOnly(2026, 11, 2),
            Deadline = new DateOnly(2026, 11, 5),
            NumberSubmissions = 2
        };
        var regradeSession = new GradingSession
        {
            GradingSessionId = Guid.NewGuid(),
            ExaminationSessionId = examSession.ExaminationSessionId,
            Title = "[Phúc khảo] Dot phuc khao",
            Type = GradingSessionType.ReGrade,
            CreatedDate = new DateOnly(2026, 11, 6),
            UpdatedDate = new DateOnly(2026, 11, 6),
            Deadline = new DateOnly(2026, 11, 10),
            NumberSubmissions = 2
        };

        var sub1 = new StudentSubmission
        {
            SubmissionId = Guid.NewGuid(),
            FileSubmissions = "sub1.docx",
            StudentId = sv1.Id,
            UploadedById = examiner.Id,
            ExaminationSessionId = examSession.ExaminationSessionId,
            Status = SubmissionStatus.Final,
            CreatedDate = DateTime.UtcNow.AddDays(-5),
            UpdatedDate = DateTime.UtcNow.AddDays(-5)
        };
        var sub2 = new StudentSubmission
        {
            SubmissionId = Guid.NewGuid(),
            FileSubmissions = "sub2.docx",
            StudentId = sv2.Id,
            UploadedById = examiner.Id,
            ExaminationSessionId = examSession.ExaminationSessionId,
            Status = SubmissionStatus.Final,
            CreatedDate = DateTime.UtcNow.AddDays(-4),
            UpdatedDate = DateTime.UtcNow.AddDays(-4)
        };

        // Monitor 1 da cham Sub 1 trong Round 1
        var round1Assignment = new Assignment
        {
            AssignmentId = Guid.NewGuid(),
            GradingSessionId = round1.GradingSessionId,
            SubmissionId = sub1.SubmissionId,
            StaffId = monitor1.Id,
            Status = AssignmentStatus.COMPLETED,
            AssignedDate = DateTime.UtcNow.AddDays(-3),
            UpdatedDate = DateTime.UtcNow.AddDays(-2)
        };

        db.Semesters.Add(semester);
        db.Staff.AddRange(monitor1, monitor2, monitor3, examiner);
        db.Students.AddRange(sv1, sv2);
        db.Examinations.Add(exam);
        db.ExaminationSessions.Add(examSession);
        db.GradingSessions.AddRange(round1, regradeSession);
        db.StudentSubmissions.AddRange(sub1, sub2);
        db.Assignments.Add(round1Assignment);

        // Both papers were appealed and the appeals were approved, so they are re-grade candidates.
        db.Applications.AddRange(CreateApprovedApplication(sub1, sv1), CreateApprovedApplication(sub2, sv2));
        await db.SaveChangesAsync();

        return (round1.GradingSessionId, regradeSession.GradingSessionId, monitor1.Id, monitor2.Id, monitor3.Id, sub1.SubmissionId, sub2.SubmissionId);
    }

    private static Staff CreateMonitor(string code, string name) => new()
    {
        Id = Guid.NewGuid(),
        StaffCode = code,
        FullName = name,
        Email = $"{code.ToLower()}@fpt.edu.vn",
        Birthday = new DateOnly(1988, 1, 1),
        PasswordHash = "hash",
        Role = UserRole.Monitor,
        IsActive = true,
        IsDeleted = false,
        CreatedDay = DateTime.UtcNow,
        UpdatedDay = DateTime.UtcNow
    };

    private static Domain.Entities.Application CreateApprovedApplication(StudentSubmission submission, Student student) => new()
    {
        Id = Guid.NewGuid(),
        SubmissionId = submission.SubmissionId,
        StudentId = student.Id,
        reason = "Phúc khảo điểm",
        Status = ApplicationStatus.APPROVED,
        ApprovedAt = DateTime.UtcNow.AddHours(-1),
        CreatedDay = DateTime.UtcNow.AddDays(-2),
        UpdatedDay = DateTime.UtcNow.AddHours(-1)
    };

    private static Student CreateStudent(string code, string name) => new()
    {
        Id = Guid.NewGuid(),
        StudentCode = code,
        FullName = name,
        Email = $"{code.ToLower()}@fpt.edu.vn",
        Birthday = new DateOnly(2004, 1, 1),
        PasswordHash = "hash",
        Major = "SE",
        CreatedDay = DateTime.UtcNow,
        UpdatedDay = DateTime.UtcNow
    };

    [Fact]
    public async Task CreateAsync_AssignsSameNumberOfSubmissionsToEachMonitor()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, _, monitor2Id, monitor3Id, sub1Id, sub2Id) = await SeedScenarioAsync(db);
        var service = new AssignmentService(
            db,
            new TestDbUnitOfWork(db),
            new Mock<IEmailService>().Object,
            NullLogger<AssignmentService>.Instance);

        var result = await service.CreateAsync(regradeSessionId, new CreateAssignmentRequest
        {
            Monitors = [monitor2Id, monitor3Id],
            SubmissionPerMonitor = 1
        });

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Data);
        Assert.Equal(2, result.Data.Count);
        Assert.Single(result.Data, assignment => assignment.StaffId == monitor2Id);
        Assert.Single(result.Data, assignment => assignment.StaffId == monitor3Id);
        Assert.Contains(result.Data, assignment => assignment.SubmissionId == sub1Id);
        Assert.Contains(result.Data, assignment => assignment.SubmissionId == sub2Id);
    }

    [Fact]
    public async Task CreateAsync_NotEnoughForRequestedCount_StillGivesEveryMonitorOne()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, _, monitor2Id, monitor3Id, _, _) = await SeedScenarioAsync(db);
        var service = new AssignmentService(
            db,
            new TestDbUnitOfWork(db),
            new Mock<IEmailService>().Object,
            NullLogger<AssignmentService>.Instance);

        // 2 monitors x 2 submissions requested, but only 2 submissions exist.
        var result = await service.CreateAsync(regradeSessionId, new CreateAssignmentRequest
        {
            Monitors = [monitor2Id, monitor3Id],
            SubmissionPerMonitor = 2
        });

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Data);
        Assert.Equal(2, result.Data.Count);
        Assert.Single(result.Data, assignment => assignment.StaffId == monitor2Id);
        Assert.Single(result.Data, assignment => assignment.StaffId == monitor3Id);
    }

    [Fact]
    public async Task CreateAsync_NotEnoughForEveryMonitor_ReturnsInsufficientFailure()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, monitor1Id, monitor2Id, monitor3Id, _, _) = await SeedScenarioAsync(db);
        var service = new AssignmentService(
            db,
            new TestDbUnitOfWork(db),
            new Mock<IEmailService>().Object,
            NullLogger<AssignmentService>.Instance);

        // 3 monitors but only 2 submissions: at least one monitor would get nothing.
        var result = await service.CreateAsync(regradeSessionId, new CreateAssignmentRequest
        {
            Monitors = [monitor2Id, monitor3Id, monitor1Id],
            SubmissionPerMonitor = 1
        });

        Assert.False(result.IsSuccess);
        Assert.Equal("INSUFFICIENT_SUBMISSIONS", result.ErrorCode);
    }

    [Fact]
    public async Task UpdateAsync_ReassignToRound1Monitor_ReturnsDuplicateMonitorFailure()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, monitor1Id, monitor2Id, monitor3Id, sub1Id, _) = await SeedScenarioAsync(db);
        var service = new AssignmentService(
            db,
            new TestDbUnitOfWork(db),
            new Mock<IEmailService>().Object,
            NullLogger<AssignmentService>.Instance);

        // Assign Sub1 cho Monitor 2 ở đợt phúc khảo
        var created = await service.CreateAsync(regradeSessionId, new CreateAssignmentRequest
        {
            Monitors = [monitor2Id],
            SubmissionPerMonitor = 1
        });
        var assignmentId = created.Data![0].AssignmentId;

        // Cố tình đổi sang Monitor 1 (người đã chấm Sub1 ở Round 1) -> bị chặn!
        var duplicateAttempt = await service.UpdateAsync(regradeSessionId, assignmentId, new UpdateAssignmentRequest
        {
            StaffId = monitor1Id
        });
        Assert.False(duplicateAttempt.IsSuccess);
        Assert.Equal("MONITOR_DUPLICATE_SUBMISSION", duplicateAttempt.ErrorCode);

        // Đổi sang Monitor 3 (chưa từng chấm Sub1) -> thành công!
        var validReassign = await service.UpdateAsync(regradeSessionId, assignmentId, new UpdateAssignmentRequest
        {
            StaffId = monitor3Id
        });
        Assert.True(validReassign.IsSuccess);
        Assert.Equal(monitor3Id, validReassign.Data!.StaffId);
    }
    [Fact]
    public async Task UpdateAsync_MovingGradedAssignmentBackToInProgress_ReturnsInvalidStatusTransition()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (round1SessionId, _, _, _, _, _, _) = await SeedScenarioAsync(db);
        var service = new AssignmentService(
            db,
            new TestDbUnitOfWork(db),
            new Mock<IEmailService>().Object,
            NullLogger<AssignmentService>.Instance);
        var assignmentId = await db.Assignments
            .Where(a => a.GradingSessionId == round1SessionId)
            .Select(a => a.AssignmentId)
            .SingleAsync();

        // The round 1 assignment is already graded, so it cannot go back to IN_PROGRESS.
        var result = await service.UpdateAsync(round1SessionId, assignmentId, new UpdateAssignmentRequest
        {
            Status = AssignmentStatus.IN_PROGRESS
        });

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_STATUS_TRANSITION", result.ErrorCode);
        var stored = await db.Assignments.SingleAsync(a => a.AssignmentId == assignmentId);
        Assert.Equal(AssignmentStatus.COMPLETED, stored.Status);
    }

    [Fact]
    public async Task UpdateAsync_MovingOverdueAssignmentToCompleted_IsAllowed()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (round1SessionId, _, _, _, _, _, _) = await SeedScenarioAsync(db);
        var service = new AssignmentService(
            db,
            new TestDbUnitOfWork(db),
            new Mock<IEmailService>().Object,
            NullLogger<AssignmentService>.Instance);
        var assignment = await db.Assignments.SingleAsync(a => a.GradingSessionId == round1SessionId);
        assignment.Status = AssignmentStatus.OVERDUE;
        await db.SaveChangesAsync();

        // OVERDUE is a side state, so the assignment can still be completed afterwards.
        var result = await service.UpdateAsync(round1SessionId, assignment.AssignmentId, new UpdateAssignmentRequest
        {
            Status = AssignmentStatus.COMPLETED
        });

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.Error}");
        Assert.Equal(AssignmentStatus.COMPLETED, assignment.Status);
    }

    [Fact]
    public async Task CreateAsync_RegradeSession_SkipsSubmissionsWithoutApprovedAppeal()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, _, monitor2Id, _, sub1Id, sub2Id) = await SeedScenarioAsync(db);

        // Sub 2's appeal is still pending, so only Sub 1 may be graded in the re-grade round.
        var pending = await db.Applications.SingleAsync(a => a.SubmissionId == sub2Id);
        pending.Status = ApplicationStatus.PENDING;
        await db.SaveChangesAsync();

        var result = await CreateService(db).CreateAsync(regradeSessionId, new CreateAssignmentRequest
        {
            Monitors = [monitor2Id],
            SubmissionPerMonitor = 2
        });

        Assert.True(result.IsSuccess);
        var assignment = Assert.Single(result.Data!);
        Assert.Equal(sub1Id, assignment.SubmissionId);
    }

    [Fact]
    public async Task CreateAsync_NormalSession_SkipsSubmissionsAlreadyInAGradingSession()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (round1SessionId, _, _, monitor2Id, _, sub1Id, sub2Id) = await SeedScenarioAsync(db);

        // Sub 1 already belongs to round 1, so a normal grading session only takes Sub 2.
        var result = await CreateService(db).CreateAsync(round1SessionId, new CreateAssignmentRequest
        {
            Monitors = [monitor2Id],
            SubmissionPerMonitor = 2
        });

        Assert.True(result.IsSuccess);
        var assignment = Assert.Single(result.Data!);
        Assert.Equal(sub2Id, assignment.SubmissionId);
    }

    private static AssignmentService CreateService(TestDbContext db) => new(
        db,
        new TestDbUnitOfWork(db),
        new Mock<IEmailService>().Object,
        NullLogger<AssignmentService>.Instance);

    private static async Task LinkMonitorToStudentOfAsync(TestDbContext db, Guid submissionId, Guid monitorId)
    {
        var submission = await db.StudentSubmissions.Include(s => s.ExaminationSession).SingleAsync(s => s.SubmissionId == submissionId);
        db.StudentSemesters.Add(new StudentSemester
        {
            StudentId = submission.StudentId,
            SemesterId = submission.ExaminationSession!.SemesterId,
            StaffId = monitorId
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task CreateAsync_Round1MonitorInRegrade_OnlyGetsSubmissionsTheyHaveNotGraded()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, monitor1Id, _, _, sub1Id, sub2Id) = await SeedScenarioAsync(db);

        // Monitor 1 graded Sub 1 in round 1, so only Sub 2 may go to them in the regrade.
        var result = await CreateService(db).CreateAsync(regradeSessionId, new CreateAssignmentRequest
        {
            Monitors = [monitor1Id],
            SubmissionPerMonitor = 2
        });

        Assert.True(result.IsSuccess);
        var assignment = Assert.Single(result.Data!);
        Assert.Equal(sub2Id, assignment.SubmissionId);
        Assert.DoesNotContain(result.Data!, a => a.SubmissionId == sub1Id);
    }

    [Fact]
    public async Task CreateAsync_SkipsStudentsLinkedToTheMonitor()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, _, monitor2Id, _, sub1Id, sub2Id) = await SeedScenarioAsync(db);
        await LinkMonitorToStudentOfAsync(db, sub2Id, monitor2Id);

        var result = await CreateService(db).CreateAsync(regradeSessionId, new CreateAssignmentRequest
        {
            Monitors = [monitor2Id],
            SubmissionPerMonitor = 2
        });

        Assert.True(result.IsSuccess);
        var assignment = Assert.Single(result.Data!);
        Assert.Equal(sub1Id, assignment.SubmissionId);
    }

    [Fact]
    public async Task CreateAsync_MonitorWithNoEligibleSubmission_ReturnsSpecificFailure()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, monitor1Id, _, _, _, sub2Id) = await SeedScenarioAsync(db);
        // Sub 1 was graded by Monitor 1 in round 1 and Sub 2's student is linked to Monitor 1.
        await LinkMonitorToStudentOfAsync(db, sub2Id, monitor1Id);

        var result = await CreateService(db).CreateAsync(regradeSessionId, new CreateAssignmentRequest
        {
            Monitors = [monitor1Id],
            SubmissionPerMonitor = 1
        });

        Assert.False(result.IsSuccess);
        Assert.Equal("MONITOR_NO_ELIGIBLE_SUBMISSION", result.ErrorCode);
        Assert.Empty(db.Assignments.Where(a => a.GradingSessionId == regradeSessionId));
    }

    [Fact]
    public async Task CreateAsync_SpreadsWorkloadEvenly()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, _, monitor2Id, monitor3Id, _, _) = await SeedScenarioAsync(db);

        var result = await CreateService(db).CreateAsync(regradeSessionId, new CreateAssignmentRequest
        {
            Monitors = [monitor2Id, monitor3Id],
            SubmissionPerMonitor = 5
        });

        Assert.True(result.IsSuccess);
        Assert.Single(result.Data!, a => a.StaffId == monitor2Id);
        Assert.Single(result.Data!, a => a.StaffId == monitor3Id);
    }

    [Fact]
    public async Task CreateAsync_FeasibleAllocationWithReassignment_SucceedsInsteadOfDeadlock()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, _, monitor2Id, monitor3Id, sub1Id, sub2Id) = await SeedScenarioAsync(db);

        // Setup:
        // monitor2 is eligible for both sub1 and sub2.
        // monitor3 is linked to sub2's student (so monitor3 can ONLY grade sub1).
        // If monitor2 greedily took sub1 first, monitor3 would have no eligible submissions!
        // With bipartite matching reassignment, monitor2 gets sub2 and monitor3 gets sub1.
        await LinkMonitorToStudentOfAsync(db, sub2Id, monitor3Id);

        var result = await CreateService(db).CreateAsync(regradeSessionId, new CreateAssignmentRequest
        {
            Monitors = [monitor2Id, monitor3Id],
            SubmissionPerMonitor = 1
        });

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Data!.Count);
        Assert.Contains(result.Data, a => a.StaffId == monitor3Id && a.SubmissionId == sub1Id);
        Assert.Contains(result.Data, a => a.StaffId == monitor2Id && a.SubmissionId == sub2Id);
    }

    [Fact]
    public async Task CreateAsync_MonitorWithPastDeadlineInProgressAssignment_IsAssignable()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, _, monitor2Id, _, _, _) = await SeedScenarioAsync(db);

        // Create an older grading session whose deadline was yesterday
        var pastSession = new GradingSession
        {
            GradingSessionId = Guid.NewGuid(),
            Title = "Past Session",
            Deadline = VietnamTime.Today.AddDays(-1)
        };
        db.GradingSessions.Add(pastSession);

        // Assign monitor2 to an IN_PROGRESS assignment in that expired session
        db.Assignments.Add(new Assignment
        {
            AssignmentId = Guid.NewGuid(),
            StaffId = monitor2Id,
            SubmissionId = Guid.NewGuid(),
            GradingSessionId = pastSession.GradingSessionId,
            GradingSession = pastSession,
            Status = AssignmentStatus.IN_PROGRESS
        });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.CreateAsync(regradeSessionId, new CreateAssignmentRequest
        {
            Monitors = [monitor2Id],
            SubmissionPerMonitor = 1
        });

        // Monitor2 should be considered AVAILABLE and assignable
        Assert.True(result.IsSuccess);
        Assert.Contains(result.Data!, a => a.StaffId == monitor2Id && a.GradingSessionId == regradeSessionId);
    }

    [Fact]
    public async Task CreateManualAsync_AssignsListedSubmissionsToOneMonitor()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, _, monitor2Id, _, sub1Id, sub2Id) = await SeedScenarioAsync(db);

        // Seeded submissions are already final; start from "just uploaded" so the
        // Grading transition is observable.
        foreach (var seeded in await db.StudentSubmissions.ToListAsync())
            seeded.Status = SubmissionStatus.Submitted;
        await db.SaveChangesAsync();

        var result = await CreateService(db).CreateManualAsync(regradeSessionId, new CreateManualAssignmentRequest
        {
            MonitorId = monitor2Id,
            SubmissionIds = [sub1Id, sub2Id]
        });

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Data!.Count);
        Assert.All(result.Data, a => Assert.Equal(monitor2Id, a.StaffId));
        Assert.All(result.Data, a => Assert.Equal(AssignmentStatus.IN_PROGRESS, a.Status));
        Assert.Equal(2, await db.Assignments.CountAsync(a => a.GradingSessionId == regradeSessionId));
        Assert.All(
            await db.StudentSubmissions.ToListAsync(),
            submission => Assert.Equal(SubmissionStatus.Grading, submission.Status));
    }

    [Fact]
    public async Task CreateManualAsync_SubmissionNotInGradingSession_ReturnsNotFound()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, _, monitor2Id, _, _, _) = await SeedScenarioAsync(db);

        var result = await CreateService(db).CreateManualAsync(regradeSessionId, new CreateManualAssignmentRequest
        {
            MonitorId = monitor2Id,
            SubmissionIds = [Guid.NewGuid()]
        });

        Assert.False(result.IsSuccess);
        Assert.Equal("SUBMISSION_NOT_FOUND", result.ErrorCode);
        Assert.Empty(db.Assignments.Where(a => a.GradingSessionId == regradeSessionId));
    }

    [Fact]
    public async Task CreateManualAsync_SubmissionAlreadyAssigned_ReturnsConflict()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (round1SessionId, _, _, monitor2Id, _, sub1Id, _) = await SeedScenarioAsync(db);
        var service = CreateService(db);

        // Sub 1 is already monitored in round 1 by monitor 1.
        var result = await service.CreateManualAsync(round1SessionId, new CreateManualAssignmentRequest
        {
            MonitorId = monitor2Id,
            SubmissionIds = [sub1Id]
        });

        Assert.False(result.IsSuccess);
        Assert.Equal("SUBMISSION_ALREADY_ASSIGNED", result.ErrorCode);
    }

    [Fact]
    public async Task CreateManualAsync_MonitorLinkedToStudent_IsRejected()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, _, monitor2Id, _, _, sub2Id) = await SeedScenarioAsync(db);
        await LinkMonitorToStudentOfAsync(db, sub2Id, monitor2Id);

        var result = await CreateService(db).CreateManualAsync(regradeSessionId, new CreateManualAssignmentRequest
        {
            MonitorId = monitor2Id,
            SubmissionIds = [sub2Id]
        });

        Assert.False(result.IsSuccess);
        Assert.Equal("MONITOR_LINKED_TO_STUDENT", result.ErrorCode);
    }

    [Fact]
    public async Task CreateManualAsync_MonitorWhoGradedSubmissionInOtherSession_IsRejected()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, monitor1Id, _, _, sub1Id, _) = await SeedScenarioAsync(db);

        var result = await CreateService(db).CreateManualAsync(regradeSessionId, new CreateManualAssignmentRequest
        {
            MonitorId = monitor1Id,
            SubmissionIds = [sub1Id]
        });

        Assert.False(result.IsSuccess);
        Assert.Equal("MONITOR_DUPLICATE_SUBMISSION", result.ErrorCode);
    }

    private static async Task AddExtraSubmissionsAsync(TestDbContext db, params string[] studentCodes)
    {
        var examinationSessionId = (await db.ExaminationSessions.FirstAsync()).ExaminationSessionId;
        var uploaderId = (await db.Staff.FirstAsync(s => s.Role == UserRole.Examiner)).Id;

        for (var i = 0; i < studentCodes.Length; i++)
        {
            var student = CreateStudent(studentCodes[i], $"Extra Student {i}");
            var submission = new StudentSubmission
            {
                SubmissionId = Guid.NewGuid(),
                FileSubmissions = $"extra{i}.docx",
                StudentId = student.Id,
                UploadedById = uploaderId,
                ExaminationSessionId = examinationSessionId,
                Status = SubmissionStatus.Submitted,
                CreatedDate = DateTime.UtcNow.AddMinutes(i),
                UpdatedDate = DateTime.UtcNow.AddMinutes(i)
            };

            db.Students.Add(student);
            db.StudentSubmissions.Add(submission);
            // Extra papers are seeded as approved appeals so they are re-grade candidates.
            db.Applications.Add(CreateApprovedApplication(submission, student));
        }

        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task CreateAutoAsync_AssignsEachMonitorItsOwnNumberOfSubmissions()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, _, monitor2Id, monitor3Id, _, _) = await SeedScenarioAsync(db);
        await AddExtraSubmissionsAsync(db, "SE180003", "SE180004");

        var result = await CreateService(db).CreateAutoAsync(regradeSessionId,
        [
            new AutoAssignmentMonitorRequest { MonitorId = monitor2Id, NumberSubmission = 3 },
            new AutoAssignmentMonitorRequest { MonitorId = monitor3Id, NumberSubmission = 1 }
        ]);

        Assert.True(result.IsSuccess);
        Assert.Equal(4, result.Data!.Count);
        Assert.Equal(3, result.Data!.Count(a => a.StaffId == monitor2Id));
        Assert.Single(result.Data!, a => a.StaffId == monitor3Id);
        Assert.Equal(4, await db.Assignments.CountAsync(a => a.GradingSessionId == regradeSessionId));
    }

    [Fact]
    public async Task CreateAutoAsync_QuotaHigherThanAvailable_StillGivesEveryMonitorOne()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, _, monitor2Id, monitor3Id, _, _) = await SeedScenarioAsync(db);

        var result = await CreateService(db).CreateAutoAsync(regradeSessionId,
        [
            new AutoAssignmentMonitorRequest { MonitorId = monitor2Id, NumberSubmission = 5 },
            new AutoAssignmentMonitorRequest { MonitorId = monitor3Id, NumberSubmission = 5 }
        ]);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Data!.Count);
        Assert.Single(result.Data!, a => a.StaffId == monitor2Id);
        Assert.Single(result.Data!, a => a.StaffId == monitor3Id);
    }

    [Fact]
    public async Task CreateAutoAsync_NotEnoughForEveryMonitor_ReturnsInsufficientFailure()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, monitor1Id, monitor2Id, monitor3Id, _, _) = await SeedScenarioAsync(db);

        var result = await CreateService(db).CreateAutoAsync(regradeSessionId,
        [
            new AutoAssignmentMonitorRequest { MonitorId = monitor2Id, NumberSubmission = 1 },
            new AutoAssignmentMonitorRequest { MonitorId = monitor3Id, NumberSubmission = 1 },
            new AutoAssignmentMonitorRequest { MonitorId = monitor1Id, NumberSubmission = 1 }
        ]);

        Assert.False(result.IsSuccess);
        Assert.Equal("INSUFFICIENT_SUBMISSIONS", result.ErrorCode);
        Assert.Empty(db.Assignments.Where(a => a.GradingSessionId == regradeSessionId));
    }

    [Fact]
    public async Task CreateAutoAsync_ZeroNumberSubmission_ReturnsFailure()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, _, monitor2Id, _, _, _) = await SeedScenarioAsync(db);

        var result = await CreateService(db).CreateAutoAsync(regradeSessionId,
        [
            new AutoAssignmentMonitorRequest { MonitorId = monitor2Id, NumberSubmission = 0 }
        ]);

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_SUBMISSIONS_PER_MONITOR", result.ErrorCode);
    }

    [Fact]
    public async Task CreateAutoAsync_DuplicateMonitor_ReturnsFailure()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, _, monitor2Id, _, _, _) = await SeedScenarioAsync(db);

        var result = await CreateService(db).CreateAutoAsync(regradeSessionId,
        [
            new AutoAssignmentMonitorRequest { MonitorId = monitor2Id, NumberSubmission = 1 },
            new AutoAssignmentMonitorRequest { MonitorId = monitor2Id, NumberSubmission = 1 }
        ]);

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_MONITORS", result.ErrorCode);
    }

    [Fact]
    public async Task CreateAutoAsync_FeasibleAllocationWithReassignment_SucceedsInsteadOfDeadlock()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, _, monitor2Id, monitor3Id, sub1Id, sub2Id) = await SeedScenarioAsync(db);

        // monitor2 is eligible for both submissions, monitor3 only for sub1 (linked to sub2's student).
        await LinkMonitorToStudentOfAsync(db, sub2Id, monitor3Id);

        var result = await CreateService(db).CreateAutoAsync(regradeSessionId,
        [
            new AutoAssignmentMonitorRequest { MonitorId = monitor2Id, NumberSubmission = 1 },
            new AutoAssignmentMonitorRequest { MonitorId = monitor3Id, NumberSubmission = 1 }
        ]);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Data!.Count);
        Assert.Contains(result.Data!, a => a.StaffId == monitor3Id && a.SubmissionId == sub1Id);
        Assert.Contains(result.Data!, a => a.StaffId == monitor2Id && a.SubmissionId == sub2Id);
    }

    [Fact]
    public async Task CreateAutoAsync_MonitorWithNoEligibleSubmission_ReturnsSpecificFailure()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, monitor1Id, _, _, _, sub2Id) = await SeedScenarioAsync(db);
        // Sub 1 was graded by Monitor 1 in round 1 and Sub 2's student is linked to Monitor 1.
        await LinkMonitorToStudentOfAsync(db, sub2Id, monitor1Id);

        var result = await CreateService(db).CreateAutoAsync(regradeSessionId,
        [
            new AutoAssignmentMonitorRequest { MonitorId = monitor1Id, NumberSubmission = 1 }
        ]);

        Assert.False(result.IsSuccess);
        Assert.Equal("MONITOR_NO_ELIGIBLE_SUBMISSION", result.ErrorCode);
    }

    // Puts the monitor on an in-progress assignment in a different (still open) grading session.
    // officialAt adds an OFFICIAL grading history for that submission at the given moment.
    private static async Task AddBusyAssignmentInOtherSessionAsync(
        TestDbContext db, Guid monitorId, DateTime assignedDate, DateTime? officialAt)
    {
        var examinationSessionId = (await db.ExaminationSessions.FirstAsync()).ExaminationSessionId;
        var uploaderId = (await db.Staff.FirstAsync(s => s.Role == UserRole.Examiner)).Id;

        var student = CreateStudent("SE190001", "Busy Student");
        var submission = new StudentSubmission
        {
            SubmissionId = Guid.NewGuid(),
            FileSubmissions = "busy.docx",
            StudentId = student.Id,
            UploadedById = uploaderId,
            ExaminationSessionId = examinationSessionId,
            Status = SubmissionStatus.Grading,
            CreatedDate = DateTime.UtcNow.AddDays(-1),
            UpdatedDate = DateTime.UtcNow.AddDays(-1)
        };
        var otherSession = new GradingSession
        {
            GradingSessionId = Guid.NewGuid(),
            ExaminationSessionId = examinationSessionId,
            Title = "Other Session",
            CreatedDate = VietnamTime.Today,
            UpdatedDate = VietnamTime.Today,
            Deadline = VietnamTime.Today.AddDays(5)
        };

        db.Students.Add(student);
        db.StudentSubmissions.Add(submission);
        db.GradingSessions.Add(otherSession);
        db.Assignments.Add(new Assignment
        {
            AssignmentId = Guid.NewGuid(),
            StaffId = monitorId,
            SubmissionId = submission.SubmissionId,
            GradingSessionId = otherSession.GradingSessionId,
            Status = AssignmentStatus.IN_PROGRESS,
            AssignedDate = assignedDate,
            UpdatedDate = assignedDate
        });

        if (officialAt.HasValue)
        {
            db.SubmissionGradingHistories.Add(new SubmissionGradingHistory
            {
                HistoryId = Guid.NewGuid(),
                SubmissionId = submission.SubmissionId,
                EvaluationType = EvaluationType.Lecturer,
                GradingRound = 1,
                TotalScore = 8,
                Status = SubmissionGradingHistoryStatus.OFFICIAL,
                CreatedAt = officialAt.Value
            });
        }

        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task CreateAsync_MonitorBusyElsewhereWithAllSubmissionsOfficial_IsAssignable()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, _, monitor2Id, _, _, _) = await SeedScenarioAsync(db);
        await AddBusyAssignmentInOtherSessionAsync(
            db, monitor2Id, VietnamTime.Now.AddHours(-2), VietnamTime.Now.AddHours(-1));

        var result = await CreateService(db).CreateAsync(regradeSessionId, new CreateAssignmentRequest
        {
            Monitors = [monitor2Id],
            SubmissionPerMonitor = 1
        });

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.Error}");
        Assert.Single(result.Data!);
    }

    [Fact]
    public async Task CreateAsync_MonitorBusyElsewhereWithUnofficialSubmission_IsRejected()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, _, monitor2Id, _, _, _) = await SeedScenarioAsync(db);
        await AddBusyAssignmentInOtherSessionAsync(db, monitor2Id, VietnamTime.Now.AddHours(-2), null);

        var result = await CreateService(db).CreateAsync(regradeSessionId, new CreateAssignmentRequest
        {
            Monitors = [monitor2Id],
            SubmissionPerMonitor = 1
        });

        Assert.False(result.IsSuccess);
        Assert.Equal("MONITOR_BUSY_IN_ANOTHER_GRADING_SESSION", result.ErrorCode);
    }

    [Fact]
    public async Task CreateAutoAsync_MonitorBusyElsewhereWithAllSubmissionsOfficial_IsAssignable()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, _, monitor2Id, _, _, _) = await SeedScenarioAsync(db);
        await AddBusyAssignmentInOtherSessionAsync(
            db, monitor2Id, VietnamTime.Now.AddHours(-2), VietnamTime.Now.AddHours(-1));

        var result = await CreateService(db).CreateAutoAsync(regradeSessionId,
        [
            new AutoAssignmentMonitorRequest { MonitorId = monitor2Id, NumberSubmission = 1 }
        ]);

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.Error}");
        Assert.Single(result.Data!);
    }

    [Fact]
    public async Task CreateAsync_OfficialGradeFromBeforeTheAssignment_StillCountsAsBusy()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, regradeSessionId, _, monitor2Id, _, _, _) = await SeedScenarioAsync(db);
        var now = VietnamTime.Now;
        // Official result from an earlier round: the new assignment is still ungraded.
        await AddBusyAssignmentInOtherSessionAsync(db, monitor2Id, now, now.AddDays(-2));

        var result = await CreateService(db).CreateAsync(regradeSessionId, new CreateAssignmentRequest
        {
            Monitors = [monitor2Id],
            SubmissionPerMonitor = 1
        });

        Assert.False(result.IsSuccess);
        Assert.Equal("MONITOR_BUSY_IN_ANOTHER_GRADING_SESSION", result.ErrorCode);
    }
}
