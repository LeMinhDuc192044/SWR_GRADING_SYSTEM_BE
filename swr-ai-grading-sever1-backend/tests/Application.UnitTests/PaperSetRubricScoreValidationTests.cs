using Application.Common.Interfaces;
using Application.DTOs.PaperSets;
using Application.Interfaces;
using Application.Services;
using Application.UnitTests.Helpers;
using ClosedXML.Excel;
using Domain.Entities;
using Domain.Enums;
using Moq;

namespace Application.UnitTests;

public class PaperSetRubricScoreValidationTests
{
    private static PaperSetService CreateService(
        IApplicationDbContext db,
        Mock<IPaperSetRepository> repository,
        Mock<ISupabaseStorage> storage)
    {
        repository.Setup(r => r.IsCodeExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        repository.Setup(r => r.AddAsync(It.IsAny<PaperSet>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        storage.Setup(s => s.UploadAsync(
                It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        storage.Setup(s => s.GetMetadataAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SupabaseFileMetadata
            {
                FileName = "rubric.xlsx",
                ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                FileSize = 4096
            });

        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        return new PaperSetService(
            repository.Object,
            new Mock<IExaminationRepository>().Object,
            storage.Object,
            unitOfWork.Object,
            new Mock<IUserRepository>().Object,
            db);
    }

    /// <summary>Builds a rubric sheet in the header format the parser understands (Criteria / MaxScore / Guideline).</summary>
    private static MaterialFileUpload RubricFile(params (string Criteria, decimal Point)[] rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Rubric");
        sheet.Cell(1, 2).Value = "Criteria";
        sheet.Cell(1, 3).Value = "MaxScore";
        sheet.Cell(1, 4).Value = "Guideline";

        for (var i = 0; i < rows.Length; i++)
        {
            sheet.Cell(i + 2, 2).Value = rows[i].Criteria;
            sheet.Cell(i + 2, 3).Value = (double)rows[i].Point;
            sheet.Cell(i + 2, 4).Value = "Guideline";
        }

        var content = new MemoryStream();
        workbook.SaveAs(content);
        content.Position = 0;

        return new MaterialFileUpload
        {
            FileType = PaperSetFileType.AnswerRubric,
            FileName = "rubric.xlsx",
            ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            Content = content,
            Length = content.Length
        };
    }

    private static List<CreateQuestionInput> Questions() =>
    [
        new() { QuestionNumber = 1, Title = "Question 1", Content = "Content 1", Point = 4m },
        new() { QuestionNumber = 2, Title = "Question 2", Content = "Content 2", Point = 6m }
    ];

    [Fact]
    public async Task CreateAsync_RubricCriteriaMatchEveryQuestionPoint_Succeeds()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var service = CreateService(db, new Mock<IPaperSetRepository>(), new Mock<ISupabaseStorage>());

        var result = await service.CreateAsync(
            "Paper",
            null,
            Questions(),
            [RubricFile(("Question 1.1 Requirements", 2m), ("Question 1.2 Diagrams", 2m), ("Question 2.1 Stories", 6m))],
            Guid.NewGuid());

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(2, result.Data![0].TotalQuestions);
    }

    [Fact]
    public async Task CreateAsync_RubricCriteriaDoNotMatchAQuestionPoint_IsRejected()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var repository = new Mock<IPaperSetRepository>();
        var service = CreateService(db, repository, new Mock<ISupabaseStorage>());

        var result = await service.CreateAsync(
            "Paper",
            null,
            Questions(),
            [RubricFile(("Question 1.1 Requirements", 1.5m), ("Question 1.2 Diagrams", 1.5m), ("Question 2.1 Stories", 6m))],
            Guid.NewGuid());

        Assert.False(result.IsSuccess);
        Assert.Equal("RUBRIC_SCORE_MISMATCH", result.ErrorCode);
        repository.Verify(
            r => r.AddAsync(It.IsAny<PaperSet>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task AddFilesAsync_RubricCriteriaDoNotMatchAQuestionPoint_IsRejectedBeforeUpload()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var now = DateTime.UtcNow;
        var paperSet = new PaperSet
        {
            PaperSetId = Guid.NewGuid(),
            PaperSetCode = "PS001",
            Description = "Paper",
            TotalQuestions = 2,
            FileType = PaperSetFileType.Question,
            CreatedDate = now,
            UpdatedDate = now,
            Status = PaperSetStatus.Ready,
            UploadedById = Guid.NewGuid()
        };

        db.PaperSets.Add(paperSet);
        db.Questions.AddRange(
            new Question
            {
                QuestionId = Guid.NewGuid(), Title = "Question 1", Content = "Content 1", Point = 4m,
                PaperSetId = paperSet.PaperSetId, CreatedDay = now, UpdatedDay = now
            },
            new Question
            {
                QuestionId = Guid.NewGuid(), Title = "Question 2", Content = "Content 2", Point = 6m,
                PaperSetId = paperSet.PaperSetId, CreatedDay = now, UpdatedDay = now
            });
        db.SaveChanges();

        var repository = new Mock<IPaperSetRepository>();
        repository.Setup(r => r.GetByIdAsync(paperSet.PaperSetId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(paperSet);

        var storage = new Mock<ISupabaseStorage>();
        var service = CreateService(db, repository, storage);

        var result = await service.AddFilesAsync(
            paperSet.PaperSetId,
            [RubricFile(("Question 1.1 Requirements", 2m), ("Question 2.1 Stories", 5m))]);

        Assert.False(result.IsSuccess);
        Assert.Equal("RUBRIC_SCORE_MISMATCH", result.ErrorCode);
        storage.Verify(
            s => s.UploadAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>A workbook the rubric parser cannot read, so it must not be silently ignored.</summary>
    private static MaterialFileUpload RubricWithoutCriteria()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Rubric");
        sheet.Cell(1, 1).Value = "Summary";
        sheet.Cell(2, 1).Value = "Nothing to grade";

        var content = new MemoryStream();
        workbook.SaveAs(content);
        content.Position = 0;

        return new MaterialFileUpload
        {
            FileType = PaperSetFileType.AnswerRubric,
            FileName = "rubric.xlsx",
            ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            Content = content,
            Length = content.Length
        };
    }

    [Fact]
    public async Task CreateAsync_RubricCannotBeRead_IsRejected()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var repository = new Mock<IPaperSetRepository>();
        var service = CreateService(db, repository, new Mock<ISupabaseStorage>());

        var result = await service.CreateAsync(
            "Paper",
            null,
            Questions(),
            [RubricWithoutCriteria()],
            Guid.NewGuid());

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_RUBRIC_CRITERIA_FOUND", result.ErrorCode);
        repository.Verify(
            r => r.AddAsync(It.IsAny<PaperSet>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task AddFilesAsync_RubricCannotBeRead_IsRejectedBeforeUpload()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var now = DateTime.UtcNow;
        var paperSet = new PaperSet
        {
            PaperSetId = Guid.NewGuid(),
            PaperSetCode = "PS001",
            Description = "Paper",
            TotalQuestions = 1,
            FileType = PaperSetFileType.Question,
            CreatedDate = now,
            UpdatedDate = now,
            Status = PaperSetStatus.Ready,
            UploadedById = Guid.NewGuid()
        };

        db.PaperSets.Add(paperSet);
        db.Questions.Add(new Question
        {
            QuestionId = Guid.NewGuid(), Title = "Question 1", Content = "Content 1", Point = 10m,
            PaperSetId = paperSet.PaperSetId, CreatedDay = now, UpdatedDay = now
        });
        db.SaveChanges();

        var repository = new Mock<IPaperSetRepository>();
        repository.Setup(r => r.GetByIdAsync(paperSet.PaperSetId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(paperSet);

        var storage = new Mock<ISupabaseStorage>();
        var service = CreateService(db, repository, storage);

        var result = await service.AddFilesAsync(paperSet.PaperSetId, [RubricWithoutCriteria()]);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_RUBRIC_CRITERIA_FOUND", result.ErrorCode);
        storage.Verify(
            s => s.UploadAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
