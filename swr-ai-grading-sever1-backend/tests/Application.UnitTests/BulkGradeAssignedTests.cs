using Application.Common.Interfaces;
using Application.DTOs.Grading;
using Application.DTOs.GradingDiaries;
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
/// GradeAllAssignedAsync: grades every unfinished assignment of one monitor with AI.
/// </summary>
public class BulkGradeAssignedTests
{
    private sealed class TestDbUnitOfWork : IUnitOfWork
    {
        private readonly TestDbContext _db;
        public TestDbUnitOfWork(TestDbContext db) => _db = db;
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => _db.SaveChangesAsync(ct);
    }

    private static SubmissionGradingService CreateService(TestDbContext db, IGeminiAIService gemini)
        => new(
            db,
            new TestDbUnitOfWork(db),
            gemini,
            new Mock<ISupabaseStorage>().Object,
            new Mock<IImageUrlProvider>().Object);

    private static Mock<IGeminiAIService> GeminiReturning(Guid questionId, decimal score = 4m)
    {
        var gemini = new Mock<IGeminiAIService>();
        gemini.Setup(g => g.GradeSubmissionAnswersAsync(
                It.IsAny<IReadOnlyList<(Question Question, SubmissionParsedAnswer ParsedAnswer)>>(),
                It.IsAny<string>(),
                It.IsAny<List<DocxImageDto>?>(),
                It.IsAny<IReadOnlyList<FailingCriteria>?>(),
                It.IsAny<GivenFileGradingContextDto?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GradingResultDto
            {
                TotalScore = score,
                OverallComment = "bulk grading",
                CriteriaScores =
                [
                    new CriterionScoreDto { QuestionId = questionId, ActualScore = score, Comment = "ok" }
                ]
            });
        return gemini;
    }

    private static async Task<(Guid MonitorId, Guid SubmissionId, Guid QuestionId, Guid GradingSessionId)>
        SeedAssignedSubmissionAsync(
            TestDbContext db, AssignmentStatus status = AssignmentStatus.IN_PROGRESS, bool withParsedAnswer = true)
    {
        var monitor = new Staff
        {
            Id = Guid.NewGuid(),
            StaffCode = "MON01",
            FullName = "Monitor One",
            Email = "mon01@fpt.edu.vn",
            Birthday = new DateOnly(1988, 1, 1),
            PasswordHash = "hash",
            Role = UserRole.Monitor,
            IsActive = true,
            IsDeleted = false,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var examinationSessionId = Guid.NewGuid();
        var submission = new StudentSubmission
        {
            SubmissionId = Guid.NewGuid(),
            FileSubmissions = "se180001.docx",
            StudentId = Guid.NewGuid(),
            UploadedById = monitor.Id,
            ExaminationSessionId = examinationSessionId,
            Status = SubmissionStatus.Submitted,
            CreatedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow
        };

        var paperSet = new PaperSet
        {
            PaperSetId = Guid.NewGuid(),
            PaperSetCode = "PS01",
            Description = "Paper Set",
            UploadedById = monitor.Id,
            CreatedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow,
            Status = PaperSetStatus.Ready,
            TotalQuestions = 1
        };

        var question = new Question
        {
            QuestionId = Guid.NewGuid(),
            PaperSetId = paperSet.PaperSetId,
            Title = "Q1",
            Content = "Use Case Diagram",
            Point = 5m,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var gradingSession = new GradingSession
        {
            GradingSessionId = Guid.NewGuid(),
            ExaminationSessionId = examinationSessionId,
            Title = "Cham dot 1",
            CreatedDate = DateOnly.FromDateTime(DateTime.UtcNow),
            UpdatedDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Deadline = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3)),
            NumberSubmissions = 1
        };

        var assignment = new Assignment
        {
            AssignmentId = Guid.NewGuid(),
            GradingSessionId = gradingSession.GradingSessionId,
            SubmissionId = submission.SubmissionId,
            StaffId = monitor.Id,
            Status = status,
            AssignedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow
        };

        db.Staff.Add(monitor);
        db.StudentSubmissions.Add(submission);
        db.PaperSets.Add(paperSet);
        db.Questions.Add(question);
        db.GradingSessions.Add(gradingSession);
        db.Assignments.Add(assignment);

        if (withParsedAnswer)
            db.SubmissionParsedAnswers.Add(new SubmissionParsedAnswer
            {
                ParsedAnswerId = Guid.NewGuid(),
                SubmissionId = submission.SubmissionId,
                QuestionId = question.QuestionId,
                ExtractedText = "Student answer Q1",
                CreatedAt = DateTime.UtcNow
            });

        await db.SaveChangesAsync();
        return (monitor.Id, submission.SubmissionId, question.QuestionId, gradingSession.GradingSessionId);
    }

    [Fact]
    public async Task GradeAllAssignedAsync_GradesTheMonitorsSubmission()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (monitorId, submissionId, questionId, _) = await SeedAssignedSubmissionAsync(db);
        var service = CreateService(db, GeminiReturning(questionId).Object);

        var result = await service.GradeAllAssignedAsync(monitorId);

        Assert.True(result.IsSuccess, result.Error);
        var data = result.Data!;
        Assert.Equal(1, data.Total);
        Assert.Equal(1, data.Graded);
        Assert.Equal(0, data.Failed);
        Assert.Equal(0, data.Remaining);

        var item = Assert.Single(data.Items);
        Assert.True(item.Success, item.Error);
        Assert.Equal(submissionId, item.SubmissionId);
        Assert.NotNull(item.HistoryId);
        Assert.Equal(4m, item.TotalScore);

        // AI grading writes a draft history for the submission.
        Assert.True(await db.SubmissionGradingHistories.AnyAsync(h => h.SubmissionId == submissionId));
    }

    [Fact]
    public async Task GradeAllAssignedAsync_SkipsCompletedAssignments()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (monitorId, _, questionId, _) = await SeedAssignedSubmissionAsync(db, AssignmentStatus.COMPLETED);
        var service = CreateService(db, GeminiReturning(questionId).Object);

        var result = await service.GradeAllAssignedAsync(monitorId);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(0, result.Data!.Total);
        Assert.Empty(result.Data.Items);
    }

    [Fact]
    public async Task GradeAllAssignedAsync_WithoutParsedAnswers_ReportsTheFailure()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (monitorId, _, questionId, _) = await SeedAssignedSubmissionAsync(db, withParsedAnswer: false);
        var service = CreateService(db, GeminiReturning(questionId).Object);

        var result = await service.GradeAllAssignedAsync(monitorId);

        Assert.True(result.IsSuccess, result.Error);
        var data = result.Data!;
        Assert.Equal(1, data.Total);
        Assert.Equal(0, data.Graded);
        Assert.Equal(1, data.Failed);
        var item = Assert.Single(data.Items);
        Assert.False(item.Success);
        Assert.Equal("NO_PARSED_ANSWERS", item.ErrorCode);
    }

    [Fact]
    public async Task GradeAllAssignedAsync_UnknownMonitor_IsRejected()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var service = CreateService(db, new Mock<IGeminiAIService>().Object);

        var result = await service.GradeAllAssignedAsync(Guid.NewGuid());

        Assert.False(result.IsSuccess);
        Assert.Equal("MONITOR_NOT_FOUND", result.ErrorCode);
    }
}
