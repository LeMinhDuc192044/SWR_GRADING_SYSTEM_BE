using Application.Common;
using Domain.Entities;

namespace Application.UnitTests;

public class DiagramCoreNameMatchingTests
{
    private static Diagram Diagram(string name) => new()
    {
        DiagramId = Guid.NewGuid(),
        Name = name
    };

    [Theory]
    [InlineData("Use Case Diagram")]
    [InlineData("S\u01a1 \u0111\u1ed3 Use Case")]
    [InlineData("Use Case")]
    public void CoreName_DropsTheDiagramWord(string name)
    {
        Assert.Equal("use case", DiagramNameMatcher.CoreName(name));
    }

    [Theory]
    [InlineData("Context Diagram", "Draw a context diagram to describe the scope.")]
    [InlineData("ERD Diagram", "Draw a conceptual ERD for the system.")]
    [InlineData("Use Case Diagram", "List the actors of the use case.")]
    public void Match_QuestionMentionsTheCoreName_ConnectsTheDiagram(string diagramName, string content)
    {
        var diagram = Diagram(diagramName);
        var other = Diagram("Swimlane Diagram");

        var match = DiagramNameMatcher.Match("Question 3", content, [other, diagram]);

        Assert.Equal(diagram.DiagramId, match);
    }

    [Fact]
    public void Match_QuestionDoesNotMentionAnyCoreName_ReturnsNull()
    {
        var useCase = Diagram("Use Case Diagram");

        var match = DiagramNameMatcher.Match(
            "Question 1", "Complete all parts of the software requirements specification template.", [useCase]);

        Assert.Null(match);
    }
}