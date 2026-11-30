using Application.Services;

namespace Application.UnitTests;

public class PaperSetQuestionContextTests
{
    private const string PaperWithContext =
        "SWR302_FA25_PE1\n" +
        "In many residential areas, snakes are appearing with increasing frequency.\n" +
        "The proposed solution is the SnakeGuard AI-Powered Snake Rescue system.\n" +
        "Page 1 | 1\n" +
        "Question 1 (0.5 point): Complete all parts of the template provided.\n" +
        "Question 2 (2.5 points): Draw a context diagram to describe the scope.\n" +
        "Question 3 (4.0 points): Draw a use case diagram based on the answer in question 2.";

    [Fact]
    public void ParseTextDocument_KeepsTheSharedContextBeforeTheFirstQuestion()
    {
        var result = PaperSetQuestionDocumentParser.ParseTextDocument(PaperWithContext);

        Assert.True(result.IsSuccess, result.Error);
        var document = result.Data!;

        Assert.Equal(3, document.Questions.Count);
        Assert.NotNull(document.Context);
        Assert.Contains("In many residential areas", document.Context);
        Assert.Contains("SnakeGuard AI-Powered Snake Rescue system", document.Context);
        Assert.DoesNotContain("Page 1 | 1", document.Context);
        Assert.DoesNotContain("Question 1", document.Context);

        // The context is not repeated inside the questions; each question keeps only its own text.
        Assert.Equal("Question 1: Complete all parts of the template provided.", document.Questions[0].Title);
        Assert.Equal(0.5m, document.Questions[0].Point);
        Assert.DoesNotContain("SnakeGuard", document.Questions[0].Content);
    }

    [Fact]
    public void ParseTextDocument_WithoutPreamble_LeavesContextEmpty()
    {
        var result = PaperSetQuestionDocumentParser.ParseTextDocument(
            "Question 1 (5 points): Explain the actor.\nQuestion 2 (5 points): Draw the ERD.");

        Assert.True(result.IsSuccess, result.Error);
        Assert.Null(result.Data!.Context);
        Assert.Equal(2, result.Data.Questions.Count);
    }

    [Fact]
    public void ParseText_StillReturnsQuestionsOnly()
    {
        var result = PaperSetQuestionDocumentParser.ParseText(PaperWithContext);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(3, result.Data!.Count);
    }
}