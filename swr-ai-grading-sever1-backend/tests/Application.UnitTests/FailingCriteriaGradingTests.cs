using Application.Common.Interfaces;
using Application.DTOs.GradingDiaries;
using Application.Interfaces;
using Application.Services;
using Application.UnitTests.Helpers;
using Domain.Entities;
using Domain.Enums;
using Moq;

namespace Application.UnitTests;

public class FailingCriteriaGradingTests
{
    private sealed class TestDbUnitOfWork : IUnitOfWork
    {
        private readonly TestDbContext _db;
        public TestDbUnitOfWork(TestDbContext db) => _db = db;
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => _db.SaveChangesAsync(ct);
    }

    [Fact]
    public async Task GradeWithAiAsync_SendsCurrentFailingCriteria_AndCommentsEveryTriggeredCode()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (monitorId, submissionId, q1Id, q2Id) = await SeedAsync(db);

        IReadOnlyList<FailingCriteria>? sentCriteria = null;
        var gemini = new Mock<IGeminiAIService>();
        gemini.Setup(g => g.GradeSubmissionAnswersAsync(
                It.IsAny<IReadOnlyList<(Question Question, SubmissionParsedAnswer ParsedAnswer)>>(),
                It.IsAny<string>(),
                It.IsAny<List<DocxImageDto>?>(),
                It.IsAny<IReadOnlyList<FailingCriteria>?>(),
                It.IsAny<GivenFileGradingContextDto?>(),
                It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<(Question, SubmissionParsedAnswer)>, string, List<DocxImageDto>?, IReadOnlyList<FailingCriteria>?, GivenFileGradingContextDto?, CancellationToken>(
                (_, _, _, criteria, _, _) => sentCriteria = criteria)
            .ReturnsAsync(new GradingResultDto
            {
                TotalScore = 5m,
                OverallComment = "Missing identification.",
                CriteriaScores =
                [
                    new CriterionScoreDto { QuestionId = q1Id, ActualScore = 0m, Comment = "Question failed." },
                    new CriterionScoreDto { QuestionId = q2Id, ActualScore = 5m, Comment = "Fine." }
                ],
                FailingCriteriaResults =
                [
                    new FailingCriteriaResultDto
                    {
                        Code = "FC-01",
                        Area = "Q1 - Cover page",
                        Matched = true,
                        Comment = "FC-01: project name is empty."
                    },
                    new FailingCriteriaResultDto
                    {
                        Code = "FC-02",
                        Area = "Q2 - Context diagram",
                        Matched = false,
                        Comment = "Diagram is present."
                    }
                ]
            });

        var service = new SubmissionGradingService(
            db, new TestDbUnitOfWork(db), gemini.Object,
            new Mock<ISupabaseStorage>().Object, new Mock<IImageUrlProvider>().Object);

        var result = await service.GradeWithAiAsync(submissionId, monitorId);

        Assert.True(result.IsSuccess, result.Error);

        // Only the criteria of the current failing rubric were sent.
        Assert.NotNull(sentCriteria);
        Assert.Equal(["FC-01", "FC-02"], sentCriteria!.Select(c => c.Code).ToArray());

        var q1 = result.Data!.Details.Single(d => d.QuestionId == q1Id);
        var q2 = result.Data.Details.Single(d => d.QuestionId == q2Id);
        Assert.Equal(0m, q1.Score);
        Assert.Contains("FC-01", q1.Comment);
        Assert.Contains("Fail Q1", q1.Comment);
        Assert.Contains("project name is empty", q1.Comment);
        Assert.DoesNotContain("FC-01", q2.Comment);
        Assert.Equal("Fine.", q2.Comment);

        // The triggered code and consequence are also kept in the overall feedback.
        Assert.Contains("FC-01", result.Data.GeneralFeedback);
        Assert.Contains("Missing identification.", result.Data.GeneralFeedback);
        Assert.DoesNotContain("FC-02", result.Data.GeneralFeedback);
    }

    [Fact]
    public async Task GradeWithAiAsync_RetriesFailingCriteriaTheAiLeftOut()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (monitorId, submissionId, q1Id, q2Id) = await SeedAsync(db);

        var sentBatches = new List<IReadOnlyList<FailingCriteria>>();
        var gemini = new Mock<IGeminiAIService>();
        gemini.Setup(g => g.GradeSubmissionAnswersAsync(
                It.IsAny<IReadOnlyList<(Question Question, SubmissionParsedAnswer ParsedAnswer)>>(),
                It.IsAny<string>(),
                It.IsAny<List<DocxImageDto>?>(),
                It.IsAny<IReadOnlyList<FailingCriteria>?>(),
                It.IsAny<GivenFileGradingContextDto?>(),
                It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<(Question, SubmissionParsedAnswer)>, string, List<DocxImageDto>?, IReadOnlyList<FailingCriteria>?, GivenFileGradingContextDto?, CancellationToken>(
                (_, _, _, criteria, _, _) => sentBatches.Add(criteria ?? []))
            .ReturnsAsync(() => sentBatches.Count == 1
                ? new GradingResultDto
                {
                    CriteriaScores =
                    [
                        new CriterionScoreDto { QuestionId = q1Id, ActualScore = 2m, Comment = "OK." },
                        new CriterionScoreDto { QuestionId = q2Id, ActualScore = 5m, Comment = "OK." }
                    ],
                    FailingCriteriaResults =
                    [
                        new FailingCriteriaResultDto
                        {
                            Code = "FC-01",
                            Area = "Q1 - Cover page",
                            Matched = false,
                            Comment = "Header is correct."
                        }
                    ]
                }
                : new GradingResultDto
                {
                    FailingCriteriaResults =
                    [
                        new FailingCriteriaResultDto
                        {
                            Code = "FC-02",
                            Area = "Q2 - Context diagram",
                            Matched = true,
                            Comment = "FC-02: context diagram is missing."
                        }
                    ]
                });

        var service = new SubmissionGradingService(
            db, new TestDbUnitOfWork(db), gemini.Object,
            new Mock<ISupabaseStorage>().Object, new Mock<IImageUrlProvider>().Object);

        var result = await service.GradeWithAiAsync(submissionId, monitorId);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(2, sentBatches.Count);
        Assert.Equal(["FC-01", "FC-02"], sentBatches[0].Select(c => c.Code).ToArray());
        Assert.Equal(["FC-02"], sentBatches[1].Select(c => c.Code).ToArray());

        var q2 = result.Data!.Details.Single(d => d.QuestionId == q2Id);
        Assert.Equal(5m, q2.Score);
        Assert.Contains("FC-02", q2.Comment);
        Assert.Contains("Fail Q2", q2.Comment);
        Assert.Contains("FC-02", result.Data.GeneralFeedback);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GradeWithAiAsync_SendsGivenFileOnlyWhenItIsCurrent(bool isCurrent)
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (monitorId, submissionId, q1Id, q2Id) = await SeedAsync(db, isCurrent);

        GivenFileGradingContextDto? sentGivenFile = null;
        var gemini = new Mock<IGeminiAIService>();
        gemini.Setup(g => g.ExtractTextFromDocxAsync(It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("OFFICIAL TEMPLATE CONTENT");
        gemini.Setup(g => g.GradeSubmissionAnswersAsync(
                It.IsAny<IReadOnlyList<(Question Question, SubmissionParsedAnswer ParsedAnswer)>>(),
                It.IsAny<string>(),
                It.IsAny<List<DocxImageDto>?>(),
                It.IsAny<IReadOnlyList<FailingCriteria>?>(),
                It.IsAny<GivenFileGradingContextDto?>(),
                It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<(Question, SubmissionParsedAnswer)>, string, List<DocxImageDto>?, IReadOnlyList<FailingCriteria>?, GivenFileGradingContextDto?, CancellationToken>(
                (_, _, _, _, givenFile, _) => sentGivenFile = givenFile)
            .ReturnsAsync(new GradingResultDto
            {
                TotalScore = 5m,
                CriteriaScores =
                [
                    new CriterionScoreDto { QuestionId = q1Id, ActualScore = 0m, Comment = "" },
                    new CriterionScoreDto { QuestionId = q2Id, ActualScore = 5m, Comment = "" }
                ]
            });

        var storage = new Mock<ISupabaseStorage>();
        storage.Setup(s => s.DownloadAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StoredFileDownload
            {
                Content = new MemoryStream([1, 2, 3]),
                ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                FileName = "template.docx"
            });

        var service = new SubmissionGradingService(
            db, new TestDbUnitOfWork(db), gemini.Object,
            storage.Object, new Mock<IImageUrlProvider>().Object);

        var result = await service.GradeWithAiAsync(submissionId, monitorId);

        Assert.True(result.IsSuccess, result.Error);
        if (isCurrent)
        {
            Assert.NotNull(sentGivenFile);
            Assert.Equal("Official Template.docx", sentGivenFile!.DisplayName);
            Assert.Equal("OFFICIAL TEMPLATE CONTENT", sentGivenFile.Content);
            Assert.Equal("Bui Thanh Phong", sentGivenFile.StudentFullName);
            Assert.Equal("SE192051", sentGivenFile.StudentCode);
            Assert.Equal("2026-12-01", sentGivenFile.ExamDate);
        }
        else
        {
            Assert.Null(sentGivenFile);
        }
    }

    [Fact]
    public async Task GradeWithAiAsync_WhenSubmissionDoesNotUseGivenFileTemplate_ForcesFc01AndZeroesEveryScore()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (monitorId, submissionId, q1Id, q2Id) = await SeedAsync(db, givenFileIsCurrent: true, templateCompliance: true);

        var templateContent = """
            Q1 (0.5 point):
            Software Requirements Specification
            <Project>[Student must replace this line by the name of project in the exam paper]
            Q2 (2.5 points):
            <Student must replace this line, answer Q2>
            Q3 (4.0 point):
            <Student must replace this line>
            Q4 (3.0 points):
            <Student must replace this line>
            """;
        var gemini = new Mock<IGeminiAIService>();
        gemini.Setup(g => g.ExtractTextFromDocxAsync(It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(templateContent);
        gemini.Setup(g => g.GradeSubmissionAnswersAsync(
                It.IsAny<IReadOnlyList<(Question Question, SubmissionParsedAnswer ParsedAnswer)>>(),
                It.IsAny<string>(),
                It.IsAny<List<DocxImageDto>?>(),
                It.IsAny<IReadOnlyList<FailingCriteria>?>(),
                It.IsAny<GivenFileGradingContextDto?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GradingResultDto
            {
                TotalScore = 7m,
                OverallComment = "Diagram is wrong.",
                CriteriaScores =
                [
                    new CriterionScoreDto { QuestionId = q1Id, ActualScore = 2m, Comment = "Done." },
                    new CriterionScoreDto { QuestionId = q2Id, ActualScore = 5m, Comment = "Done." }
                ],
                FailingCriteriaResults =
                [
                    new FailingCriteriaResultDto
                    {
                        Code = "FC-01",
                        Area = "Mandatory Template Compliance",
                        Matched = false,
                        Comment = "Template looks fine."
                    }
                ]
            });

        var storage = new Mock<ISupabaseStorage>();
        storage.Setup(s => s.DownloadAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StoredFileDownload
            {
                Content = new MemoryStream([1, 2, 3]),
                ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                FileName = "template.docx"
            });

        var service = new SubmissionGradingService(
            db, new TestDbUnitOfWork(db), gemini.Object,
            storage.Object, new Mock<IImageUrlProvider>().Object);

        var result = await service.GradeWithAiAsync(submissionId, monitorId);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(0m, result.Data!.TotalScore);
        Assert.Equal(0m, result.Data.Details.Single(d => d.QuestionId == q1Id).Score);
        Assert.Equal(0m, result.Data.Details.Single(d => d.QuestionId == q2Id).Score);
        Assert.Contains("FC-01", result.Data.GeneralFeedback);
        Assert.Contains("missing Given File sections", result.Data.GeneralFeedback);
        Assert.Contains("Q1 (0.5 point)", result.Data.GeneralFeedback);
    }

    [Fact]
    public async Task GradeWithAiAsync_WhenSubmissionUsesGivenFileTemplate_KeepsFc01NotMatched()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (monitorId, submissionId, q1Id, q2Id) = await SeedAsync(db, givenFileIsCurrent: true, templateCompliance: true);

        var templateContent = """
            Q1 (0.5 point):
            Software Requirements Specification
            Q2 (2.5 points):
            Context Diagram
            """;
        foreach (var answer in db.SubmissionParsedAnswers)
            answer.ExtractedText = "Q1 (0.5 point): Software Requirements Specification. Q2 (2.5 points): Context diagram.";
        await db.SaveChangesAsync();

        var gemini = new Mock<IGeminiAIService>();
        gemini.Setup(g => g.ExtractTextFromDocxAsync(It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(templateContent);
        gemini.Setup(g => g.GradeSubmissionAnswersAsync(
                It.IsAny<IReadOnlyList<(Question Question, SubmissionParsedAnswer ParsedAnswer)>>(),
                It.IsAny<string>(),
                It.IsAny<List<DocxImageDto>?>(),
                It.IsAny<IReadOnlyList<FailingCriteria>?>(),
                It.IsAny<GivenFileGradingContextDto?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GradingResultDto
            {
                TotalScore = 7m,
                OverallComment = "Diagram is wrong.",
                CriteriaScores =
                [
                    new CriterionScoreDto { QuestionId = q1Id, ActualScore = 2m, Comment = "" },
                    new CriterionScoreDto { QuestionId = q2Id, ActualScore = 5m, Comment = "" }
                ],
                FailingCriteriaResults =
                [
                    new FailingCriteriaResultDto
                    {
                        Code = "FC-01",
                        Area = "Mandatory Template Compliance",
                        Matched = false,
                        Comment = "Uses the Given File template."
                    }
                ]
            });

        var storage = new Mock<ISupabaseStorage>();
        storage.Setup(s => s.DownloadAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StoredFileDownload
            {
                Content = new MemoryStream([1, 2, 3]),
                ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                FileName = "template.docx"
            });

        var service = new SubmissionGradingService(
            db, new TestDbUnitOfWork(db), gemini.Object,
            storage.Object, new Mock<IImageUrlProvider>().Object);

        var result = await service.GradeWithAiAsync(submissionId, monitorId);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(7m, result.Data!.TotalScore);
        Assert.Equal(2m, result.Data.Details.Single(d => d.QuestionId == q1Id).Score);
        Assert.Equal(5m, result.Data.Details.Single(d => d.QuestionId == q2Id).Score);
        Assert.DoesNotContain("FC-01", result.Data.GeneralFeedback);
    }

    [Fact]
    public async Task GradeWithAiAsync_WholeExamZeroConsequence_ZeroesEveryScoreEvenWithoutGivenFile()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (monitorId, submissionId, q1Id, q2Id) = await SeedAsync(db, templateCompliance: true);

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
                TotalScore = 7m,
                CriteriaScores =
                [
                    new CriterionScoreDto { QuestionId = q1Id, ActualScore = 2m, Comment = "" },
                    new CriterionScoreDto { QuestionId = q2Id, ActualScore = 5m, Comment = "" }
                ],
                FailingCriteriaResults =
                [
                    new FailingCriteriaResultDto
                    {
                        Code = "FC-01",
                        Area = "Mandatory Template Compliance",
                        Matched = true,
                        Comment = "FC-01: the student did not use the Given File."
                    }
                ]
            });

        var service = new SubmissionGradingService(
            db, new TestDbUnitOfWork(db), gemini.Object,
            new Mock<ISupabaseStorage>().Object, new Mock<IImageUrlProvider>().Object);

        var result = await service.GradeWithAiAsync(submissionId, monitorId);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(0m, result.Data!.TotalScore);
        Assert.Equal(0m, result.Data.Details.Single(d => d.QuestionId == q1Id).Score);
        Assert.Equal(0m, result.Data.Details.Single(d => d.QuestionId == q2Id).Score);
        Assert.Contains("FC-01", result.Data.GeneralFeedback);
        Assert.Contains("entire examination receives 0 points", result.Data.GeneralFeedback);
    }

    private static async Task<(Guid MonitorId, Guid SubmissionId, Guid Q1Id, Guid Q2Id)> SeedAsync(
        TestDbContext db, bool? givenFileIsCurrent = null, bool templateCompliance = false)
    {
        var monitor = new Staff
        {
            Id = Guid.NewGuid(),
            StaffCode = "MON01",
            FullName = "Monitor",
            Email = "mon01@fpt.edu.vn",
            Birthday = new DateOnly(1988, 1, 1),
            PasswordHash = "hash",
            Role = UserRole.Monitor,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };
        var q1 = new Question
        {
            QuestionId = Guid.NewGuid(),
            PaperSetId = Guid.NewGuid(),
            Title = "Q1",
            Content = "Cover page",
            Point = 2m,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };
        var q2 = new Question
        {
            QuestionId = Guid.NewGuid(),
            PaperSetId = q1.PaperSetId,
            Title = "Q2",
            Content = "Context diagram",
            Point = 5m,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };
        var givenFile = givenFileIsCurrent is null ? null : new GivenFile
        {
            GivenFileId = Guid.NewGuid(),
            DisplayName = "Official Template.docx",
            StoragePath = "given-files/template.docx",
            Version = 1,
            IsCurrent = givenFileIsCurrent.Value,
            CreatedDate = DateTime.UtcNow,
            UploadedById = monitor.Id
        };
        var examination = givenFile is null ? null : new Examination
        {
            ExaminationId = Guid.NewGuid(),
            Name = "PE",
            ExaminationType = ExaminationType.PE,
            StartDate = new DateOnly(2026, 12, 1),
            EndDate = new DateOnly(2026, 12, 2),
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow,
            Status = ExaminationStatus.Ongoing,
            GivenFileId = givenFile.GivenFileId,
            SemesterId = Guid.NewGuid()
        };
        var examinationSession = examination is null ? null : new ExaminationSession
        {
            ExaminationSessionId = Guid.NewGuid(),
            ExaminationCode = "S1",
            StartDate = new DateOnly(2026, 12, 1),
            StartTime = new TimeOnly(8, 0),
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow,
            Status = ExaminationSessionStatus.STARTED,
            SemesterId = examination.SemesterId,
            ExaminationId = examination.ExaminationId
        };
        var student = new Student
        {
            Id = Guid.NewGuid(),
            FullName = "Bui Thanh Phong",
            StudentCode = "SE192051",
            Major = "SE",
            Email = "SE192051@fpt.edu.vn",
            Birthday = new DateOnly(2003, 1, 1),
            PasswordHash = "hash",
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };
        var submission = new StudentSubmission
        {
            SubmissionId = Guid.NewGuid(),
            FileSubmissions = "submissions/file.docx",
            StudentId = student.Id,
            UploadedById = monitor.Id,
            Status = SubmissionStatus.Submitted,
            CreatedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow,
            ExaminationSessionId = examinationSession?.ExaminationSessionId
        };
        var gradingSession = new GradingSession
        {
            GradingSessionId = Guid.NewGuid(),
            ExaminationSessionId = Guid.NewGuid(),
            Title = "Dot 1",
            CreatedDate = new DateOnly(2026, 11, 2),
            UpdatedDate = new DateOnly(2026, 11, 2),
            Deadline = new DateOnly(2026, 11, 10),
            NumberSubmissions = 1
        };
        var assignment = new Assignment
        {
            AssignmentId = Guid.NewGuid(),
            GradingSessionId = gradingSession.GradingSessionId,
            SubmissionId = submission.SubmissionId,
            StaffId = monitor.Id,
            Status = AssignmentStatus.IN_PROGRESS,
            AssignedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow
        };
        var currentRubric = new FailingRubric
        {
            FileUrl = "failing-rubrics/current.xlsx",
            FileName = "criteria.xlsx",
            Version = 2,
            IsCurrent = true,
            CreatedDate = DateTime.UtcNow,
            UploadedById = monitor.Id,
            FailingCriteria =
            [
                templateCompliance
                    ? new FailingCriteria
                    {
                        Code = "FC-01",
                        Area = "Mandatory Template Compliance",
                        FailingDescription = "Students must complete all examination answers directly in the official Given File provided by the examiner. Students are not allowed to create a new document or use another file as a replacement for the provided template.",
                        Consequence = "The entire examination receives 0 points if the student does not use the provided Given File to complete their answers.",
                        CreatedDate = DateTime.UtcNow
                    }
                    : new FailingCriteria
                    {
                        Code = "FC-01",
                        Area = "Q1 - Cover page",
                        FailingDescription = "The student leaves required placeholders unfilled.",
                        Consequence = "Fail Q1 / apply the Q1 scoring rule.",
                        CreatedDate = DateTime.UtcNow
                    },
                new FailingCriteria
                {
                    Code = "FC-02",
                    Area = "Q2 - Context diagram",
                    FailingDescription = "The student does not provide a context diagram.",
                    Consequence = "Fail Q2 / apply the Q2 scoring rule.",
                    CreatedDate = DateTime.UtcNow
                }
            ]
        };
        var oldRubric = new FailingRubric
        {
            FileUrl = "failing-rubrics/old.xlsx",
            FileName = "old.xlsx",
            Version = 1,
            IsCurrent = false,
            CreatedDate = DateTime.UtcNow.AddDays(-1),
            UploadedById = monitor.Id,
            FailingCriteria =
            [
                new FailingCriteria
                {
                    Code = "FC-99",
                    Area = "Q1 - Cover page",
                    FailingDescription = "Old condition.",
                    Consequence = "Old consequence.",
                    CreatedDate = DateTime.UtcNow.AddDays(-1)
                }
            ]
        };
        var answer1 = new SubmissionParsedAnswer
        {
            ParsedAnswerId = Guid.NewGuid(),
            SubmissionId = submission.SubmissionId,
            QuestionId = q1.QuestionId,
            ExtractedText = "Cover page.",
            CreatedAt = DateTime.UtcNow
        };
        var answer2 = new SubmissionParsedAnswer
        {
            ParsedAnswerId = Guid.NewGuid(),
            SubmissionId = submission.SubmissionId,
            QuestionId = q2.QuestionId,
            ExtractedText = "Context diagram.",
            CreatedAt = DateTime.UtcNow
        };

        db.Staff.Add(monitor);
        db.Students.Add(student);
        db.Questions.AddRange(q1, q2);
        db.StudentSubmissions.Add(submission);
        db.GradingSessions.Add(gradingSession);
        db.Assignments.Add(assignment);
        db.FailingRubrics.AddRange(currentRubric, oldRubric);
        db.SubmissionParsedAnswers.AddRange(answer1, answer2);
        if (givenFile is not null && examination is not null && examinationSession is not null)
        {
            db.GivenFiles.Add(givenFile);
            db.Examinations.Add(examination);
            db.ExaminationSessions.Add(examinationSession);
        }
        await db.SaveChangesAsync();

        return (monitor.Id, submission.SubmissionId, q1.QuestionId, q2.QuestionId);
    }
}
