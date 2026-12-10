using System.Text;
using Application.Common.Interfaces;
using Application.DTOs.PaperSets;
using Application.Interfaces;
using Application.Services;
using Application.UnitTests.Helpers;
using Domain.Entities;
using Domain.Enums;
using Moq;

namespace Application.UnitTests;

public class PaperSetScoreValidationTests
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

    // The questions are already parsed by the caller, so a rubric upload is not read here.
    private static MaterialFileUpload RubricFile()
    {
        using var content = new MemoryStream(Encoding.UTF8.GetBytes("template"));
        return new MaterialFileUpload
        {
            FileType = PaperSetFileType.AnswerRubric,
            FileName = "rubric.xlsx",
            ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            Content = content,
            Length = content.Length
        };
    }

    [Fact]
    public async Task CreateAsync_QuestionPointsDoNotTotalTen_IsRejected()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var repository = new Mock<IPaperSetRepository>();
        var service = CreateService(db, repository, new Mock<ISupabaseStorage>());

        var questions = new List<CreateQuestionInput>
        {
            new() { QuestionNumber = 1, Title = "Question 1", Content = "Content", Point = 4m },
            new() { QuestionNumber = 2, Title = "Question 2", Content = "Content", Point = 4m }
        };

        var result = await service.CreateAsync(
            "Paper", null, questions, [RubricFile()], Guid.NewGuid());

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_TOTAL_QUESTION_SCORE", result.ErrorCode);
        repository.Verify(
            r => r.AddAsync(It.IsAny<PaperSet>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task CreateAsync_AnswerTemplateUpload_IsRejected()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var repository = new Mock<IPaperSetRepository>();
        var service = CreateService(db, repository, new Mock<ISupabaseStorage>());
        var content = new MemoryStream(Encoding.UTF8.GetBytes("template"));

        var result = await service.CreateAsync(
            "Paper",
            null,
            [new CreateQuestionInput { Title = "Question", Content = "Content", Point = 10m }],
            [
                new MaterialFileUpload
                {
                    FileType = PaperSetFileType.AnswerTemplate,
                    FileName = "template.docx",
                    Content = content,
                    Length = content.Length
                }
            ],
            Guid.NewGuid());

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_FILE_TYPE", result.ErrorCode);
    }
}
