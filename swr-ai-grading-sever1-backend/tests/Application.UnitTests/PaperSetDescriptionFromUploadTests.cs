using Application.Common.Interfaces;
using Application.DTOs.PaperSets;
using Application.Interfaces;
using Application.Services;
using Application.UnitTests.Helpers;
using Application.Validators.PaperSets;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Domain.Entities;
using Domain.Enums;
using Moq;

namespace Application.UnitTests;

public class PaperSetDescriptionFromUploadTests
{
    private static readonly string[] UniEventPaper =
    [
        "SWR302 – Software Requirements Engineering Exam",
        "Scenario: UniEvent – University Event Management System",
        "Universities organize various activities, including academic seminars, workshops, student competitions, career fairs, and cultural events.",
        "To address these problems, UniEvent – University Event Management System is proposed.",
        "The Administrator manages the overall UniEvent system.",
        "Question 1 (1.5 point): Software Functional Requirements",
        "Based on the UniEvent scenario, identify and write at least 6 functional requirements.",
        "Question 2 (3 points): Context Diagram",
        "Draw a context diagram describing the scope of the UniEvent system.",
        "Question 3 (3 points): Use Case Diagram",
        "Draw a use case diagram for the UniEvent system.",
        "Question 4 (2.5 points): User Stories",
        "Write 5 user stories describing the system's functional requirements."
    ];

    private static MemoryStream BuildPaper()
    {
        var stream = new MemoryStream();
        using (var document = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var mainPart = document.AddMainDocumentPart();
            mainPart.Document = new Document(new Body(
                UniEventPaper.Select(line => new Paragraph(new Run(new Text(line))))));
        }

        stream.Position = 0;
        return stream;
    }

    private static MaterialFileUpload QuestionFile()
    {
        var content = BuildPaper();
        return new MaterialFileUpload
        {
            FileType = PaperSetFileType.Question,
            FileName = "Quesion_file.docx",
            ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            Content = content,
            Length = content.Length
        };
    }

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
                FileName = "Quesion_file.docx",
                ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                FileSize = 5938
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

    private static List<CreateQuestionInput> ParsedQuestions() =>
    [
        new()
        {
            QuestionNumber = 1,
            Title = "Question 1: Software Functional Requirements",
            Content = "Write at least 6 functional requirements.",
            Point = 1.5m
        },
        new()
        {
            QuestionNumber = 2,
            Title = "Question 2: Context Diagram",
            Content = "Draw a context diagram for the UniEvent system.",
            Point = 3m
        }
    ];

    [Fact]
    public void CreatePaperSetRequestValidator_AllowsAnEmptyDescription()
    {
        var result = new CreatePaperSetRequestValidator().Validate(new CreatePaperSetRequest { Description = null });

        Assert.True(result.IsValid, string.Join(" ", result.Errors.Select(error => error.ErrorMessage)));
    }

    [Fact]
    public void ParseDocument_ScenarioBeforeFirstQuestion_IsExtractedWithTheQuestions()
    {
        var result = PaperSetQuestionDocumentParser.ParseDocument(QuestionFile());

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(4, result.Data!.Questions.Count);
        Assert.Equal(1.5m, result.Data.Questions[0].Point);
        Assert.Equal(2.5m, result.Data.Questions[3].Point);
        var context = result.Data.Context!;
        Assert.Contains("Scenario: UniEvent", context);
        Assert.Contains("Universities organize various activities", context);
        Assert.Contains("The Administrator manages the overall UniEvent system.", context);
        Assert.DoesNotContain("Question 1", context);
    }

    [Fact]
    public async Task CreateAsync_EmptyDescriptionAndQuestionsSent_FillsDescriptionFromTheUploadedScenario()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var service = CreateService(db, new Mock<IPaperSetRepository>(), new Mock<ISupabaseStorage>());

        var result = await service.CreateAsync(
            string.Empty, null, ParsedQuestions(), [QuestionFile()], Guid.NewGuid());

        Assert.True(result.IsSuccess, result.Error);
        var description = result.Data![0].Description;
        Assert.Contains("Scenario: UniEvent", description);
        Assert.Contains("Universities organize various activities", description);
        Assert.Contains("The Administrator manages the overall UniEvent system.", description);
        Assert.DoesNotContain("Question 1", description);
        Assert.Equal(2, result.Data[0].TotalQuestions);
    }

    [Fact]
    public async Task CreateAsync_DescriptionSent_IsKeptInsteadOfTheScenario()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var service = CreateService(db, new Mock<IPaperSetRepository>(), new Mock<ISupabaseStorage>());

        var result = await service.CreateAsync(
            "  UniEvent midterm paper  ", null, ParsedQuestions(), [QuestionFile()], Guid.NewGuid());

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal("UniEvent midterm paper", result.Data![0].Description);
    }

    [Fact]
    public async Task CreateAsync_QuestionsParsedFromThePaper_UsesTheSameScenario()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var service = CreateService(db, new Mock<IPaperSetRepository>(), new Mock<ISupabaseStorage>());

        var parsed = PaperSetQuestionDocumentParser.ParseDocument(QuestionFile()).Data!;
        var result = await service.CreateAsync(
            null!, null, parsed.Questions, [QuestionFile()], Guid.NewGuid());

        Assert.True(result.IsSuccess, result.Error);
        Assert.NotNull(parsed.Context);
        Assert.Equal(parsed.Context, result.Data![0].Description);
        Assert.Equal(4, result.Data[0].TotalQuestions);
    }
}
