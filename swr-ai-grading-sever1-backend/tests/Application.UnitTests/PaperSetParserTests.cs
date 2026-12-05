using Application.Common;
using Application.DTOs.PaperSets;
using Application.Services;
using ClosedXML.Excel;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Domain.Enums;
using Xunit;

namespace Application.UnitTests;

// Fixtures are generated in memory so the tests do not depend on real exam files.
public class PaperSetParserTests
{
    private static MemoryStream BuildQuestionDocx(params string[] paragraphs)
    {
        var ms = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            main.Document = new Document(new Body(paragraphs.Select(p => new Paragraph(new Run(new Text(p))))));
        }
        ms.Position = 0;
        return ms;
    }

    private static MemoryStream BuildRubricXlsx(params (string Criteria, decimal Max, string Guide)[] rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Rubric");
        sheet.Cell(1, 1).Value = "No";
        sheet.Cell(1, 2).Value = "Criteria";
        sheet.Cell(1, 3).Value = "MaxScore";
        sheet.Cell(1, 4).Value = "EvaluationGuideline";
        for (var i = 0; i < rows.Length; i++)
        {
            sheet.Cell(i + 2, 1).Value = i + 1;
            sheet.Cell(i + 2, 2).Value = rows[i].Criteria;
            sheet.Cell(i + 2, 3).Value = rows[i].Max;
            sheet.Cell(i + 2, 4).Value = rows[i].Guide;
        }
        var ms = new MemoryStream();
        workbook.SaveAs(ms);
        ms.Position = 0;
        return ms;
    }

    [Fact]
    public void Parse_Question_File_Docx_Returns_Expected_Questions()
    {
        using var stream = BuildQuestionDocx(
            "Question 1 (0.5 points): Describe the main actors of the system.",
            "Question 2 (3 points): Draw the Context Diagram of the system.",
            "Question 3 (4 points): Draw the Use Case Diagram for the booking function.",
            "Question 4 (2.5 points): Draw the ERD of the database.");
        var upload = new MaterialFileUpload
        {
            FileType = PaperSetFileType.Question,
            Content = stream,
            FileName = "Question_File.docx",
            Length = stream.Length
        };

        var result = PaperSetQuestionDocumentParser.Parse(upload);
        Assert.True(result.IsSuccess);
        var questions = result.Data!;

        Assert.Equal(4, questions.Count);
        Assert.Equal(0.5m, questions[0].Point);
        Assert.Equal(3.0m, questions[1].Point);
        Assert.Equal(4.0m, questions[2].Point);
        Assert.Equal(2.5m, questions[3].Point);
        Assert.Equal(10.0m, questions.Sum(q => q.Point));

        Assert.Equal("Context Diagram", questions[1].DetectedDiagramType);
        Assert.Equal("Use Case Diagram", questions[2].DetectedDiagramType);
        Assert.Equal("ERD", questions[3].DetectedDiagramType);
    }

    [Fact]
    public void Parse_SWR_Answer_Rubric_Xlsx_Returns_Expected_Rubrics()
    {
        var rows = new List<(string, decimal, string)> { ("Question 1", 0.5m, "Lists the actors") };
        rows.Add(("Question 2.1", 1.5m, "Context diagram has the system"));
        rows.Add(("Question 2.2", 1.5m, "Context diagram has the external entities"));
        for (var i = 1; i <= 15; i++)
            rows.Add(($"Question 3.{i}", i <= 10 ? 0.3m : 0.2m, "Use case criterion"));

        using var stream = BuildRubricXlsx(rows.ToArray());
        var result = PaperSetRubricParser.Parse(stream);
        Assert.True(result.IsSuccess);
        var rubrics = result.Data!;

        Assert.True(rubrics.Count >= 2);
        var q2Rubric = rubrics.FirstOrDefault(r => r.QuestionNumber == "2");
        Assert.NotNull(q2Rubric);
        Assert.Equal(3.0m, q2Rubric.TotalPoint);
        Assert.NotEmpty(q2Rubric.SubItems);

        var q3Rubric = rubrics.FirstOrDefault(r => r.QuestionNumber == "3");
        Assert.NotNull(q3Rubric);
        Assert.Equal(4.0m, q3Rubric.TotalPoint);
        Assert.NotEmpty(q3Rubric.SubItems);
        Assert.Equal(15, q3Rubric.SubItems.Count);
    }

    [Fact]
    public void Parse_De01_Rubric_Xlsx_Returns_Expected_Rubrics()
    {
        using var stream = BuildRubricXlsx(
            ("Question 1", 0.5m, "a"),
            ("Question 2", 3m, "b"),
            ("Question 3", 4m, "c"),
            ("Question 4", 2.5m, "d"));

        var result = PaperSetRubricParser.Parse(stream);
        Assert.True(result.IsSuccess);
        var rubrics = result.Data!;

        Assert.NotEmpty(rubrics);
        Assert.Equal(10.0m, rubrics.Sum(r => r.TotalPoint));
    }

    [Fact]
    public void Parse_CorruptedDocx_ReturnsInvalidQuestionDocument()
    {
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("not-a-valid-docx-zip-content"));
        var upload = new MaterialFileUpload
        {
            FileType = PaperSetFileType.Question,
            ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            Content = stream,
            FileName = "corrupted.docx",
            Length = stream.Length
        };

        var result = PaperSetQuestionDocumentParser.Parse(upload);

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_QUESTION_DOCUMENT", result.ErrorCode);
    }
}
