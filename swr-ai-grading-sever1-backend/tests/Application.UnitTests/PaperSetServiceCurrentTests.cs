using Application.Common.Interfaces;
using Application.DTOs.PaperSets;
using Application.Interfaces;
using Application.Services;
using Application.UnitTests.Helpers;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Domain.Entities;
using Domain.Enums;
using Moq;

namespace Application.UnitTests;

public class PaperSetServiceCurrentTests
{
    private readonly Mock<IPaperSetRepository> _repository = new();
    private readonly Mock<IExaminationRepository> _examinations = new();
    private readonly Mock<ISupabaseStorage> _storage = new();
    private readonly Mock<IUnitOfWork> _unitOfWork = new();

    private PaperSetService CreateService() => new(
        _repository.Object,
        _examinations.Object,
        _storage.Object,
        _unitOfWork.Object,
        new Mock<IUserRepository>().Object,
        TestDbContextFactory.Create(Guid.NewGuid().ToString()));

    // A real (minimal) .docx: the service opens the question file to read its shared context.
    private static MaterialFileUpload File(string name, bool empty = false)
    {
        var stream = new MemoryStream();
        if (!empty)
        {
            using var document = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document);
            document.AddMainDocumentPart().Document =
                new Document(new Body(new Paragraph(new Run(new Text("Question 1")))));
        }

        stream.Position = 0;
        return new MaterialFileUpload
        {
            FileType = PaperSetFileType.Question,
            FileName = name,
            Content = stream,
            Length = stream.Length
        };
    }

    private static List<CreateQuestionInput> Questions(string title = "Question 1", decimal point = 1m) =>
        [new() { QuestionNumber = 1, Title = title, Content = "Write the functional requirements.", Point = point }];

    private PaperSet ExistingPaperSet(bool isDeleted = false)
    {
        var paperSet = new PaperSet
        {
            PaperSetId = Guid.NewGuid(),
            PaperSetCode = "PS000001",
            Description = "Old description",
            TotalQuestions = 3,
            Status = PaperSetStatus.Ready,
            IsDeleted = isDeleted
        };
        _repository.Setup(r => r.GetByIdAsync(paperSet.PaperSetId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(paperSet);
        return paperSet;
    }

    private void VerifyNothingSaved() =>
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);

    [Fact]
    public async Task CreateAsync_NoFiles_ReturnsFilesRequired()
    {
        var result = await CreateService().CreateAsync("Midterm", null, Questions(), [], Guid.NewGuid());

        Assert.Equal("FILES_REQUIRED", result.ErrorCode);
        VerifyNothingSaved();
    }

    [Fact]
    public async Task CreateAsync_EmptyFileContent_ReturnsInvalidFile()
    {
        var result = await CreateService().CreateAsync("Midterm", null, Questions(), [File("paper.docx", empty: true)], Guid.NewGuid());

        Assert.Equal("INVALID_FILE", result.ErrorCode);
        VerifyNothingSaved();
    }

    [Fact]
    public async Task CreateAsync_PdfQuestionFile_ReturnsInvalidFileType()
    {
        var result = await CreateService().CreateAsync("Midterm", null, Questions(), [File("paper.pdf")], Guid.NewGuid());

        Assert.Equal("INVALID_FILE_TYPE", result.ErrorCode);
        VerifyNothingSaved();
    }

    [Fact]
    public async Task CreateAsync_NegativeQuestionPoint_ReturnsInvalidQuestion()
    {
        var result = await CreateService().CreateAsync("Midterm", null, Questions(point: -1m), [File("paper.docx")], Guid.NewGuid());

        Assert.Equal("INVALID_QUESTION", result.ErrorCode);
        VerifyNothingSaved();
    }

    [Fact]
    public async Task CreateAsync_QuestionTitleLongerThanBoundary_ReturnsTitleTooLong()
    {
        var result = await CreateService().CreateAsync("Midterm", null, Questions(new string('a', 256)), [File("paper.docx")], Guid.NewGuid());

        Assert.Equal("QUESTION_TITLE_TOO_LONG", result.ErrorCode);
        VerifyNothingSaved();
    }

    [Fact]
    public async Task CreateAsync_UnknownExamination_ReturnsExaminationNotFound()
    {
        var result = await CreateService().CreateAsync("Midterm", Guid.NewGuid(), Questions(), [File("paper.docx")], Guid.NewGuid());

        Assert.Equal("EXAMINATION_NOT_FOUND", result.ErrorCode);
        VerifyNothingSaved();
    }

    [Fact]
    public async Task UpdateAsync_ValidRequest_UpdatesPaperSetAndSaves()
    {
        var paperSet = ExistingPaperSet();

        var result = await CreateService().UpdateAsync(paperSet.PaperSetId, new UpdatePaperSetRequest
        {
            Description = "  New description  ",
            TotalQuestions = 5,
            Status = PaperSetStatus.Used
        });

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal("New description", paperSet.Description);
        Assert.Equal(5, paperSet.TotalQuestions);
        Assert.Equal(PaperSetStatus.Used, paperSet.Status);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UpdateAsync_ZeroTotalQuestions_IsAccepted()
    {
        var paperSet = ExistingPaperSet();

        var result = await CreateService().UpdateAsync(paperSet.PaperSetId, new UpdatePaperSetRequest { TotalQuestions = 0 });

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(0, paperSet.TotalQuestions);
        Assert.Equal("Old description", paperSet.Description);
    }

    [Fact]
    public async Task UpdateAsync_NegativeTotalQuestions_ReturnsInvalidTotalQuestions()
    {
        var paperSet = ExistingPaperSet();

        var result = await CreateService().UpdateAsync(paperSet.PaperSetId, new UpdatePaperSetRequest { TotalQuestions = -1 });

        Assert.Equal("INVALID_TOTAL_QUESTIONS", result.ErrorCode);
        VerifyNothingSaved();
    }

    [Fact]
    public async Task UpdateAsync_UndefinedStatus_ReturnsInvalidStatus()
    {
        var paperSet = ExistingPaperSet();

        var result = await CreateService().UpdateAsync(paperSet.PaperSetId, new UpdatePaperSetRequest { Status = (PaperSetStatus)99 });

        Assert.Equal("INVALID_STATUS", result.ErrorCode);
        VerifyNothingSaved();
    }

    [Fact]
    public async Task UpdateAsync_DeletedPaperSet_ReturnsPaperSetNotFound()
    {
        var paperSet = ExistingPaperSet(isDeleted: true);

        var result = await CreateService().UpdateAsync(paperSet.PaperSetId, new UpdatePaperSetRequest { Description = "New" });

        Assert.Equal("PAPER_SET_NOT_FOUND", result.ErrorCode);
        VerifyNothingSaved();
    }

    [Fact]
    public async Task UpdateAsync_UnknownExamination_ReturnsExaminationNotFound()
    {
        var paperSet = ExistingPaperSet();

        var result = await CreateService().UpdateAsync(paperSet.PaperSetId, new UpdatePaperSetRequest { ExaminationId = Guid.NewGuid() });

        Assert.Equal("EXAMINATION_NOT_FOUND", result.ErrorCode);
        VerifyNothingSaved();
    }
}
