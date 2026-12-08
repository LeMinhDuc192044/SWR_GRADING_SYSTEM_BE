using Application.Common.Interfaces;
using Application.DTOs.PaperSets;
using Application.Interfaces;
using Application.Services;
using Application.UnitTests.Helpers;
using ClosedXML.Excel;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Domain.Entities;
using Domain.Enums;
using Moq;

namespace Application.UnitTests;

public class PaperSetPreviewTests
{
    private static PaperSetService CreateService(IApplicationDbContext db) =>
        new(
            new Mock<IPaperSetRepository>().Object,
            new Mock<IExaminationRepository>().Object,
            new Mock<ISupabaseStorage>().Object,
            new Mock<IUnitOfWork>().Object,
            new Mock<IUserRepository>().Object,
            db);

    /// <summary>A paper with two questions worth 4 and 6 points, as the document parser reads it.</summary>
    private static MaterialFileUpload QuestionFile()
    {
        string[] lines =
        [
            "Scenario: UniEvent event management system.",
            "Question 1 (4 points): Requirements",
            "Write at least 6 functional requirements.",
            "Question 2 (6 points): Diagrams",
            "Draw the context diagram."
        ];

        var content = new MemoryStream();
        using (var document = WordprocessingDocument.Create(content, WordprocessingDocumentType.Document))
        {
            var mainPart = document.AddMainDocumentPart();
            mainPart.Document = new Document(new Body(
                lines.Select(line => new Paragraph(new Run(new Text(line))))));
        }

        content.Position = 0;
        return new MaterialFileUpload
        {
            FileType = PaperSetFileType.Question,
            FileName = "questions.docx",
            ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            Content = content,
            Length = content.Length
        };
    }

    /// <summary>A rubric sheet in the header format the parser understands (Criteria / MaxScore / Guideline).</summary>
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

    /// <summary>A workbook the rubric parser cannot read.</summary>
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
    public async Task PreviewPaperSetAsync_ReturnsTheCriteriaOfEveryQuestionWithTheirTotal()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var service = CreateService(db);

        var result = await service.PreviewPaperSetAsync(
            QuestionFile(),
            RubricFile(
                ("Question 1.1 Requirements", 2m),
                ("Question 1.2 Stories", 2m),
                ("Question 2.1 Diagram", 6m)));

        Assert.True(result.IsSuccess, result.Error);
        var preview = result.Data!;
        Assert.Equal(2, preview.Questions.Count);
        Assert.Equal(2, preview.Questions[0].Criteria.Count);
        Assert.Equal(4m, preview.Questions[0].CriteriaTotalPoint);
        Assert.Contains(preview.Questions[0].Criteria, criteria => criteria.Criteria.Contains("1.1"));
        Assert.Single(preview.Questions[1].Criteria);
        Assert.Equal(6m, preview.Questions[1].CriteriaTotalPoint);
        Assert.True(preview.Questions[0].IsScoreMatched);
        Assert.True(preview.Questions[1].IsScoreMatched);
        Assert.True(preview.IsValid, string.Join(" ", preview.Warnings));
    }

    [Fact]
    public async Task PreviewPaperSetAsync_CriteriaDoNotAddUpToTheQuestionPoint_IsFlagged()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var service = CreateService(db);

        var result = await service.PreviewPaperSetAsync(
            QuestionFile(),
            RubricFile(
                ("Question 1.1 Requirements", 1.5m),
                ("Question 1.2 Stories", 1.5m),
                ("Question 2.1 Diagram", 6m)));

        Assert.True(result.IsSuccess, result.Error);
        var first = result.Data!.Questions[0];
        Assert.False(first.IsScoreMatched);
        Assert.Equal(3m, first.CriteriaTotalPoint);
        Assert.NotNull(first.ScoreDifferenceMessage);
        Assert.False(result.Data.IsValid);
    }

    [Fact]
    public async Task PreviewPaperSetAsync_QuestionWithoutRubricCriteria_IsFlagged()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var service = CreateService(db);

        var result = await service.PreviewPaperSetAsync(
            QuestionFile(),
            RubricFile(("Question 1.1 Requirements", 4m)));

        Assert.True(result.IsSuccess, result.Error);
        var second = result.Data!.Questions[1];
        Assert.Empty(second.Criteria);
        Assert.False(second.IsScoreMatched);
        Assert.NotNull(second.ScoreDifferenceMessage);
        Assert.False(result.Data.IsValid);
    }

    [Fact]
    public async Task PreviewPaperSetAsync_UnreadableRubric_IsReportedAsAnError()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var service = CreateService(db);

        var result = await service.PreviewPaperSetAsync(QuestionFile(), RubricWithoutCriteria());

        Assert.True(result.IsSuccess, result.Error);
        Assert.Contains(result.Data!.Errors, error => error.Contains("Không đọc được file rubric"));
        Assert.False(result.Data.IsValid);
    }
}
