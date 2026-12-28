using Application.Common;
using Application.Common.Interfaces;
using Application.DTOs.Grading;
using Application.Interfaces;
using Application.Services;
using Application.UnitTests.Helpers;
using Domain.Entities;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace Application.UnitTests;

public class SubmissionGradingServiceTests
{
    private sealed class TestDbUnitOfWork : IUnitOfWork
    {
        private readonly TestDbContext _db;
        public TestDbUnitOfWork(TestDbContext db) => _db = db;
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => _db.SaveChangesAsync(ct);
    }

    private static SubmissionGradingService CreateService(TestDbContext db)
    {
        var gemini = new Mock<IGeminiAIService>();
        var storage = new Mock<ISupabaseStorage>();
        return new SubmissionGradingService(
            db, new TestDbUnitOfWork(db), gemini.Object, storage.Object, new Mock<IImageUrlProvider>().Object);
    }

    private static async Task<(
        Guid SubmissionId,
        Guid Monitor1Id,
        Guid Monitor2Id,
        Guid ParsedAnswer1Id,
        Guid ParsedAnswer2Id,
        Guid Round1OfficialHistoryId)> SeedRound1FinalizedAsync(TestDbContext db, string regradeTitle = "[Phúc khảo] Dot 2")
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
        var monitor1 = CreateMonitor("MON01");
        var monitor2 = CreateMonitor("MON02");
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
        var student = new Student
        {
            Id = Guid.NewGuid(),
            StudentCode = "SE180001",
            FullName = "Nguyen Van A",
            Email = "se180001@fpt.edu.vn",
            Birthday = new DateOnly(2004, 1, 1),
            PasswordHash = "hash",
            Major = "SE",
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };
        var paperSet = new PaperSet
        {
            PaperSetId = Guid.NewGuid(),
            PaperSetCode = "PS01",
            Description = "Paper Set",
            UploadedById = examiner.Id,
            CreatedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow,
            Status = PaperSetStatus.Ready,
            TotalQuestions = 2
        };
        var q1 = new Question
        {
            QuestionId = Guid.NewGuid(),
            PaperSetId = paperSet.PaperSetId,
            Title = "Q1",
            Content = "Use Case Diagram",
            Point = 5m,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };
        var q2 = new Question
        {
            QuestionId = Guid.NewGuid(),
            PaperSetId = paperSet.PaperSetId,
            Title = "Q2",
            Content = "Class Diagram",
            Point = 5m,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };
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
            ExaminationId = exam.ExaminationId,
            PaperSetId = paperSet.PaperSetId
        };

        var submission = new StudentSubmission
        {
            SubmissionId = Guid.NewGuid(),
            FileSubmissions = "se180001.docx",
            StudentId = student.Id,
            UploadedById = examiner.Id,
            ExaminationSessionId = examSession.ExaminationSessionId,
            Status = SubmissionStatus.Lecturer_Reviewed,
            CreatedDate = DateTime.UtcNow.AddDays(-3),
            UpdatedDate = DateTime.UtcNow.AddDays(-2)
        };

        var pa1 = new SubmissionParsedAnswer
        {
            ParsedAnswerId = Guid.NewGuid(),
            SubmissionId = submission.SubmissionId,
            QuestionId = q1.QuestionId,
            ExtractedText = "Student answer Q1",
            CreatedAt = DateTime.UtcNow.AddDays(-3)
        };
        var pa2 = new SubmissionParsedAnswer
        {
            ParsedAnswerId = Guid.NewGuid(),
            SubmissionId = submission.SubmissionId,
            QuestionId = q2.QuestionId,
            ExtractedText = "Student answer Q2",
            CreatedAt = DateTime.UtcNow.AddDays(-3)
        };

        var session1 = new GradingSession
        {
            GradingSessionId = Guid.NewGuid(),
            ExaminationSessionId = examSession.ExaminationSessionId,
            Title = "Cham dot 1",
            CreatedDate = new DateOnly(2026, 11, 2),
            UpdatedDate = new DateOnly(2026, 11, 2),
            Deadline = new DateOnly(2026, 11, 5),
            NumberSubmissions = 1
        };
        var session2 = new GradingSession
        {
            GradingSessionId = Guid.NewGuid(),
            ExaminationSessionId = examSession.ExaminationSessionId,
            Title = regradeTitle,
            CreatedDate = new DateOnly(2026, 11, 6),
            UpdatedDate = new DateOnly(2026, 11, 6),
            Deadline = new DateOnly(2026, 11, 10),
            NumberSubmissions = 1
        };

        var assign1 = new Assignment
        {
            AssignmentId = Guid.NewGuid(),
            GradingSessionId = session1.GradingSessionId,
            SubmissionId = submission.SubmissionId,
            StaffId = monitor1.Id,
            Status = AssignmentStatus.COMPLETED,
            AssignedDate = DateTime.UtcNow.AddDays(-3),
            UpdatedDate = DateTime.UtcNow.AddDays(-2)
        };
        var assign2 = new Assignment
        {
            AssignmentId = Guid.NewGuid(),
            GradingSessionId = session2.GradingSessionId,
            SubmissionId = submission.SubmissionId,
            StaffId = monitor2.Id,
            Status = AssignmentStatus.IN_PROGRESS,
            AssignedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow
        };

        var aiHistory = new SubmissionGradingHistory
        {
            HistoryId = Guid.NewGuid(),
            SubmissionId = submission.SubmissionId,
            EvaluationType = EvaluationType.AI,
            GradingRound = 0,   // a draft never takes a round number
            TotalScore = 6.0m,
            GeneralFeedback = "AI Round 1 Secret Feedback",
            Status = SubmissionGradingHistoryStatus.DRAFT,
            CreatedAt = DateTime.UtcNow.AddDays(-3).AddHours(1),
            Details =
            [
                new SubmissionItemDetail { ParsedAnswerId = pa1.ParsedAnswerId, Score = 3m, Comment = "AI Q1" },
                new SubmissionItemDetail { ParsedAnswerId = pa2.ParsedAnswerId, Score = 3m, Comment = "AI Q2" }
            ]
        };
        var lecturerOfficial = new SubmissionGradingHistory
        {
            HistoryId = Guid.NewGuid(),
            SubmissionId = submission.SubmissionId,
            EvaluationType = EvaluationType.Lecturer,
            GradingRound = 1,   // the first official grade opens round 1
            TotalScore = 5.5m,
            GeneralFeedback = "Monitor 1 Secret Feedback",
            Status = SubmissionGradingHistoryStatus.OFFICIAL,
            CreatedAt = DateTime.UtcNow.AddDays(-2),
            Details =
            [
                new SubmissionItemDetail { ParsedAnswerId = pa1.ParsedAnswerId, Score = 2.5m, Comment = "M1 Q1" },
                new SubmissionItemDetail { ParsedAnswerId = pa2.ParsedAnswerId, Score = 3.0m, Comment = "M1 Q2" }
            ]
        };

        db.Semesters.Add(semester);
        db.Staff.AddRange(monitor1, monitor2, examiner);
        db.Students.Add(student);
        db.PaperSets.Add(paperSet);
        db.Questions.AddRange(q1, q2);
        db.Examinations.Add(exam);
        db.ExaminationSessions.Add(examSession);
        db.StudentSubmissions.Add(submission);
        db.SubmissionParsedAnswers.AddRange(pa1, pa2);
        db.GradingSessions.AddRange(session1, session2);
        db.Assignments.AddRange(assign1, assign2);
        db.SubmissionGradingHistories.AddRange(aiHistory, lecturerOfficial);
        await db.SaveChangesAsync();

        return (submission.SubmissionId, monitor1.Id, monitor2.Id, pa1.ParsedAnswerId, pa2.ParsedAnswerId, lecturerOfficial.HistoryId);
    }

    private static Staff CreateMonitor(string code) => new()
    {
        Id = Guid.NewGuid(),
        StaffCode = code,
        FullName = code,
        Email = $"{code.ToLower()}@fpt.edu.vn",
        Birthday = new DateOnly(1988, 1, 1),
        PasswordHash = "hash",
        Role = UserRole.Monitor,
        IsActive = true,
        IsDeleted = false,
        CreatedDay = DateTime.UtcNow,
        UpdatedDay = DateTime.UtcNow
    };

    [Fact]
    public async Task GetHistoriesAsync_Manager_SeesAllHistoriesAndParsedAnswers()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (subId, monitor1Id, _, _, _, _) = await SeedRound1FinalizedAsync(db);
        var service = CreateService(db);

        var result = await service.GetHistoriesAsync(subId, monitor1Id, viewAllHistories: true);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Data);
        Assert.Equal(2, result.Data.Histories.Count);
        Assert.Contains(result.Data.Histories, h => h.GradingRound == 0);
        Assert.Contains(result.Data.Histories, h => h.GradingRound == 1);
        Assert.Equal(2, result.Data.ParsedAnswers.Count);
    }

    [Fact]
    public async Task GetHistoriesAsync_Monitor_SeesOnlyOwnGradingHistories()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (subId, monitor1Id, monitor2Id, _, _, _) = await SeedRound1FinalizedAsync(db);
        var service = CreateService(db);

        // Both seeded histories were created while monitor 1 held the assignment.
        var own = await service.GetHistoriesAsync(subId, monitor1Id, viewAllHistories: false);
        Assert.True(own.IsSuccess);
        Assert.Equal(2, own.Data!.Histories.Count);
        Assert.Contains(own.Data.Histories, h => h.GradingRound == 0);
        Assert.Contains(own.Data.Histories, h => h.GradingRound == 1);

        // Monitor 2 has no history in the seeded cycle, so the list is empty.
        var other = await service.GetHistoriesAsync(subId, monitor2Id, viewAllHistories: false);
        Assert.True(other.IsSuccess);
        Assert.Empty(other.Data!.Histories);
    }

    [Fact]
    public async Task ReviewAndFinalize_BlindRegradeBlocksReferencingRound1History()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (subId, _, monitor2Id, pa1Id, _, round1HistoryId) = await SeedRound1FinalizedAsync(db);
        var service = CreateService(db);

        var reviewAttempt = await service.ReviewAsync(subId, new ReviewGradingRequest
        {
            BaseHistoryId = round1HistoryId,
            Items = [new ReviewItemRequest { ParsedAnswerId = pa1Id, Score = 4m }]
        }, monitor2Id);

        Assert.False(reviewAttempt.IsSuccess);
        Assert.Equal("FORBIDDEN", reviewAttempt.ErrorCode);

        var finalizeAttempt = await service.FinalizeAsync(subId, round1HistoryId, monitor2Id);
        Assert.False(finalizeAttempt.IsSuccess);
        Assert.Equal("FORBIDDEN", finalizeAttempt.ErrorCode);
    }

    [Fact]
    public async Task Finalize_SubmissionOnReGrade_MovesOnToFinal()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (subId, _, monitor2Id, pa1Id, _, round1HistoryId) = await SeedRound1FinalizedAsync(db);
        var service = CreateService(db);

        // An approved appeal reopened the paper, so it sits on ReGrade before the second grading.
        var submission = await db.StudentSubmissions.SingleAsync(s => s.SubmissionId == subId);
        submission.Status = SubmissionStatus.ReGrade;
        await db.SaveChangesAsync();

        var draft = await service.ReviewAsync(subId, new ReviewGradingRequest
        {
            GeneralFeedback = "Re-grade feedback",
            Items = [new ReviewItemRequest { ParsedAnswerId = pa1Id, Score = 4.5m }]
        }, monitor2Id);
        Assert.True(draft.IsSuccess, draft.Error);

        var finalized = await service.FinalizeAsync(subId, draft.Data!.HistoryId, monitor2Id);
        Assert.True(finalized.IsSuccess, finalized.Error);

        // ReGrade is the last enum value, but the paper still moves on to Final.
        var saved = await db.StudentSubmissions.AsNoTracking()
            .SingleAsync(s => s.SubmissionId == subId);
        Assert.Equal(SubmissionStatus.Final, saved.Status);

        // The old OFFICIAL history keeps its status; finalizing the new result does not draft it.
        var oldOfficial = await db.SubmissionGradingHistories.AsNoTracking()
            .SingleAsync(h => h.HistoryId == round1HistoryId);
        Assert.Equal(SubmissionGradingHistoryStatus.OFFICIAL, oldOfficial.Status);
    }

    [Fact]
    public async Task ReviewAndFinalize_BlindRegradeMonitorGradesIndependentlyAndFinalizesSuccessfully()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (subId, monitor1Id, monitor2Id, pa1Id, pa2Id, _) = await SeedRound1FinalizedAsync(db);
        var service = CreateService(db);

        // Monitor 2 chấm mù độc lập (chỉ gửi Q1 = 4.5, không gửi Q2 -> Q2 mặc định 0 chứ không kế thừa 3.0 từ Round 1!)
        var draftResult = await service.ReviewAsync(subId, new ReviewGradingRequest
        {
            GeneralFeedback = "Regrade feedback by Monitor 2",
            Items = [new ReviewItemRequest { ParsedAnswerId = pa1Id, Score = 4.5m, Comment = "Good Q1" }]
        }, monitor2Id);

        Assert.True(draftResult.IsSuccess);
        Assert.Equal(0, draftResult.Data!.GradingRound); // bản nháp chưa phải một vòng chấm
        Assert.Equal(4.5m, draftResult.Data.TotalScore); // 4.5 + 0 = 4.5 (không dính 3.0 từ Round 1)
        Assert.Equal(SubmissionGradingHistoryStatus.DRAFT, draftResult.Data.Status);

        // Monitor 2 cập nhật đủ Q1 = 4.5, Q2 = 4.0 -> 8.5
        var updatedDraft = await service.ReviewAsync(subId, new ReviewGradingRequest
        {
            BaseHistoryId = draftResult.Data.HistoryId,
            GeneralFeedback = "Updated regrade feedback",
            Items = [new ReviewItemRequest { ParsedAnswerId = pa2Id, Score = 4.0m, Comment = "Good Q2" }]
        }, monitor2Id);

        Assert.True(updatedDraft.IsSuccess);
        Assert.Equal(8.5m, updatedDraft.Data!.TotalScore);
        // Vẫn là bản nháp: chỉ khi có kết quả OFFICIAL thì vòng mới tăng.
        Assert.Equal(0, updatedDraft.Data.GradingRound);

        // Monitor 2 chốt điểm Round 2 thành công mặc dù Round 1 đã có bản OFFICIAL!
        var finalized = await service.FinalizeAsync(subId, updatedDraft.Data.HistoryId, monitor2Id);
        Assert.True(finalized.IsSuccess);
        Assert.Equal(SubmissionGradingHistoryStatus.OFFICIAL, finalized.Data!.Status);
        Assert.Equal(8.5m, finalized.Data.TotalScore);
        // Chốt điểm mới mở vòng kế tiếp: round 1 đã OFFICIAL nên kết quả này thành round 2.
        Assert.Equal(2, finalized.Data.GradingRound);

        // Sau khi chốt Round 2 xong, Monitor 2 không thể chấm lại lần nữa
        var secondFinalizeAttempt = await service.ReviewAsync(subId, new ReviewGradingRequest
        {
            Items = [new ReviewItemRequest { ParsedAnswerId = pa1Id, Score = 5m }]
        }, monitor2Id);
        Assert.False(secondFinalizeAttempt.IsSuccess);
        Assert.Equal("ALREADY_FINALIZED", secondFinalizeAttempt.ErrorCode);

        // Monitor 1 cũng vẫn bị khóa vì Assignment 1 đã COMPLETED
        var monitor1Attempt = await service.FinalizeAsync(subId, updatedDraft.Data.HistoryId, monitor1Id);
        Assert.False(monitor1Attempt.IsSuccess);
        Assert.Equal("ALREADY_FINALIZED", monitor1Attempt.ErrorCode);

        // Manager view sees every grading history (Rounds 1-3).
        var overview = await service.GetHistoriesAsync(subId, monitor1Id, viewAllHistories: true);
        Assert.True(overview.IsSuccess);
        Assert.Equal(4, overview.Data!.Histories.Count);
        Assert.Contains(overview.Data.Histories, h => h.GradingRound == 1);
        Assert.Contains(overview.Data.Histories, h => h.GradingRound == 2);
        Assert.DoesNotContain(overview.Data.Histories, h => h.GradingRound > 2);
    }

    [Fact]
    public async Task FinalizeAsync_SubmissionReopenedAsReGrade_ClosesAsFinal()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (subId, monitor1Id, _, pa1Id, pa2Id, _) = await SeedRound1FinalizedAsync(db);
        var service = CreateService(db);

        // Approval of the appeal demoted every history to a draft ReGrade result, left no official
        // grade, put the submission in the re-grade state and reopened the assignment.
        var submission = await db.StudentSubmissions.SingleAsync(s => s.SubmissionId == subId);
        submission.Status = SubmissionStatus.ReGrade;
        var histories = await db.SubmissionGradingHistories.Where(h => h.SubmissionId == subId).ToListAsync();
        foreach (var history in histories)
        {
            history.Status = SubmissionGradingHistoryStatus.DRAFT;
            history.EvaluationType = EvaluationType.ReGrade;
        }
        var assignment = await db.Assignments.FirstAsync(a => a.SubmissionId == subId && a.StaffId == monitor1Id);
        assignment.Status = AssignmentStatus.IN_PROGRESS;
        await db.SaveChangesAsync();

        var draft = await service.ReviewAsync(subId, new ReviewGradingRequest
        {
            Items =
            [
                new ReviewItemRequest { ParsedAnswerId = pa1Id, Score = 4m },
                new ReviewItemRequest { ParsedAnswerId = pa2Id, Score = 4m }
            ]
        }, monitor1Id);
        Assert.True(draft.IsSuccess, $"{draft.ErrorCode}: {draft.Error}");

        var finalized = await service.FinalizeAsync(subId, draft.Data!.HistoryId, monitor1Id);
        Assert.True(finalized.IsSuccess, $"{finalized.ErrorCode}: {finalized.Error}");

        // The ReGrade state must not block the submission from reaching Final.
        Assert.Equal(SubmissionStatus.Final,
            (await db.StudentSubmissions.AsNoTracking().SingleAsync(s => s.SubmissionId == subId)).Status);
    }

    [Fact]
    public async Task ReopenedAssignment_RegradeDraftStaysInCycleAfterAppealMovesToInProgress()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (subId, monitor1Id, _, pa1Id, pa2Id, round1HistoryId) = await SeedRound1FinalizedAsync(db);
        var service = CreateService(db);

        // Appeal approved a minute ago; approval reopened monitor 1's assignment in the normal session.
        var submission = await db.StudentSubmissions.SingleAsync(s => s.SubmissionId == subId);
        var approvedAt = DateTime.UtcNow.AddMinutes(-1);
        var appeal = new Domain.Entities.Application
        {
            Id = Guid.NewGuid(),
            SubmissionId = subId,
            StudentId = submission.StudentId,
            reason = "Phúc khảo",
            Status = ApplicationStatus.APPROVED,
            CreatedDay = approvedAt.AddMinutes(-5),
            UpdatedDay = approvedAt,
            ApprovedAt = approvedAt
        };
        db.Applications.Add(appeal);
        var assignment = await db.Assignments.FirstAsync(a => a.SubmissionId == subId && a.StaffId == monitor1Id);
        assignment.Status = AssignmentStatus.IN_PROGRESS;
        await db.SaveChangesAsync();

        var draft = await service.ReviewAsync(subId, new ReviewGradingRequest
        {
            Items =
            [
                new ReviewItemRequest { ParsedAnswerId = pa1Id, Score = 4m },
                new ReviewItemRequest { ParsedAnswerId = pa2Id, Score = 4m }
            ]
        }, monitor1Id);
        Assert.True(draft.IsSuccess);

        // The manager then moves the appeal to IN_PROGRESS: UpdatedDay moves past the draft.
        appeal.Status = ApplicationStatus.IN_PROGRESS;
        appeal.UpdatedDay = DateTime.UtcNow.AddMinutes(5);
        await db.SaveChangesAsync();

        var overview = await service.GetHistoriesAsync(subId, monitor1Id, viewAllHistories: true);
        Assert.True(overview.IsSuccess);
        Assert.Contains(overview.Data!.Histories, h => h.HistoryId == draft.Data!.HistoryId);

        var finalized = await service.FinalizeAsync(subId, draft.Data!.HistoryId, monitor1Id);
        Assert.True(finalized.IsSuccess);
        Assert.Equal(8m, finalized.Data!.TotalScore);

        // Persisted side effects: the regrade result is official, the old official result keeps its
        // OFFICIAL status, the appeal is completed and the reopened assignment is graded again.
        var officials = await db.SubmissionGradingHistories.AsNoTracking()
            .Where(h => h.SubmissionId == subId && h.Status == SubmissionGradingHistoryStatus.OFFICIAL)
            .Select(h => h.HistoryId)
            .ToListAsync();
        Assert.Equal(2, officials.Count);
        Assert.Contains(draft.Data.HistoryId, officials);
        Assert.Contains(round1HistoryId, officials);
        Assert.Equal(ApplicationStatus.COMPLETED,
            (await db.Applications.AsNoTracking().SingleAsync(a => a.Id == appeal.Id)).Status);
        Assert.Equal(AssignmentStatus.COMPLETED,
            (await db.Assignments.AsNoTracking().SingleAsync(a => a.AssignmentId == assignment.AssignmentId)).Status);
    }

    [Fact]
    public async Task UpdateItemDetailAsync_BlindRegradeRejectsDetailOfPriorRound()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (subId, _, monitor2Id, _, _, _) = await SeedRound1FinalizedAsync(db);
        var service = CreateService(db);

        // A DRAFT detail from round 1 (AI) belongs to the previous cycle for the regrade monitor.
        var priorDetail = await db.SubmissionItemDetails.AsNoTracking()
            .Include(d => d.SubmissionGradingHistory)
            .FirstAsync(d => d.SubmissionGradingHistory.SubmissionId == subId
                             && d.SubmissionGradingHistory.EvaluationType == EvaluationType.AI);

        var result = await service.UpdateItemDetailAsync(priorDetail.DetailId,
            new UpdateGradingItemRequest { Score = 1m, Comment = "edited" }, monitor2Id);

        Assert.False(result.IsSuccess);
        Assert.Equal("FORBIDDEN", result.ErrorCode);
        var stored = await db.SubmissionItemDetails.AsNoTracking().SingleAsync(d => d.DetailId == priorDetail.DetailId);
        Assert.Equal(priorDetail.Score, stored.Score);
        Assert.Equal(priorDetail.Comment, stored.Comment);
    }

    [Fact]
    public async Task UpdateStatusAsync_OfficialOnAnAlreadyOfficialResult_ReturnsError()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (subId, monitor1Id, _, _, _, round1OfficialHistoryId) = await SeedRound1FinalizedAsync(db);
        var service = CreateService(db);

        // The submission was closed by the official grade.
        var submission = await db.StudentSubmissions.SingleAsync(s => s.SubmissionId == subId);
        submission.Status = SubmissionStatus.Final;
        await db.SaveChangesAsync();

        var result = await service.UpdateStatusAsync(round1OfficialHistoryId,
            new UpdateGradingStatusRequest { Status = SubmissionGradingHistoryStatus.OFFICIAL }, monitor1Id);

        Assert.False(result.IsSuccess);
        Assert.Equal("ALREADY_FINALIZED", result.ErrorCode);

        // Nothing changed: the result is still the official grade and the submission stays final.
        var storedHistory = await db.SubmissionGradingHistories.AsNoTracking()
            .SingleAsync(h => h.HistoryId == round1OfficialHistoryId);
        Assert.Equal(SubmissionGradingHistoryStatus.OFFICIAL, storedHistory.Status);
        Assert.Equal(AssignmentStatus.COMPLETED,
            (await db.Assignments.AsNoTracking().SingleAsync(a => a.SubmissionId == subId && a.StaffId == monitor1Id)).Status);
        Assert.Equal(SubmissionStatus.Final,
            (await db.StudentSubmissions.AsNoTracking().SingleAsync(s => s.SubmissionId == subId)).Status);
    }

    [Fact]
    public async Task UpdateStatusAsync_DraftRemovesTheOfficialGradeAndRestoresStatuses()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (subId, monitor1Id, _, _, _, round1OfficialHistoryId) = await SeedRound1FinalizedAsync(db);
        var service = CreateService(db);

        var submission = await db.StudentSubmissions.SingleAsync(s => s.SubmissionId == subId);
        submission.Status = SubmissionStatus.Final;
        await db.SaveChangesAsync();

        var result = await service.UpdateStatusAsync(round1OfficialHistoryId,
            new UpdateGradingStatusRequest { Status = SubmissionGradingHistoryStatus.DRAFT }, monitor1Id);

        Assert.True(result.IsSuccess);
        Assert.Equal(SubmissionGradingHistoryStatus.DRAFT, result.Data!.Status);

        // No official grade is left, so the assignment can be graded again and the submission is no
        // longer final (the lecturer results keep it at lecturer reviewed).
        Assert.Equal(AssignmentStatus.IN_PROGRESS,
            (await db.Assignments.AsNoTracking().SingleAsync(a => a.SubmissionId == subId && a.StaffId == monitor1Id)).Status);
        Assert.Equal(SubmissionStatus.Lecturer_Reviewed,
            (await db.StudentSubmissions.AsNoTracking().SingleAsync(s => s.SubmissionId == subId)).Status);
    }

    [Fact]
    public async Task UpdateStatusAsync_OfficialWhenAnotherResultIsOfficial_ReturnsError()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (subId, _, monitor2Id, pa1Id, pa2Id, round1OfficialHistoryId) = await SeedRound1FinalizedAsync(db);
        var service = CreateService(db);

        var draft = await service.ReviewAsync(subId, new ReviewGradingRequest
        {
            Items =
            [
                new ReviewItemRequest { ParsedAnswerId = pa1Id, Score = 4m },
                new ReviewItemRequest { ParsedAnswerId = pa2Id, Score = 4m }
            ]
        }, monitor2Id);
        Assert.True(draft.IsSuccess);

        var result = await service.UpdateStatusAsync(draft.Data!.HistoryId,
            new UpdateGradingStatusRequest { Status = SubmissionGradingHistoryStatus.OFFICIAL }, monitor2Id);

        Assert.False(result.IsSuccess);
        Assert.Equal("ALREADY_FINALIZED", result.ErrorCode);

        // The existing official grade is untouched and the draft stays a draft.
        var officials = await db.SubmissionGradingHistories.AsNoTracking()
            .Where(h => h.SubmissionId == subId && h.Status == SubmissionGradingHistoryStatus.OFFICIAL)
            .ToListAsync();
        Assert.Single(officials);
        Assert.Equal(round1OfficialHistoryId, officials[0].HistoryId);
        Assert.Equal(SubmissionGradingHistoryStatus.DRAFT,
            (await db.SubmissionGradingHistories.AsNoTracking().SingleAsync(h => h.HistoryId == draft.Data.HistoryId)).Status);
    }
}
