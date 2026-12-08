using Application.Common.Interfaces;
using Application.DTOs.Questions;
using Application.DTOs.PaperSets;
using Application.Interfaces;
using Application.Services;
using Application.UnitTests.Helpers;
using Domain.Entities;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace Application.UnitTests;

public class QuestionCriteriaUpdateTests
{
    private static PaperSetService CreateService(IApplicationDbContext db) => new(
        new Mock<IPaperSetRepository>().Object,
        new Mock<IExaminationRepository>().Object,
        new Mock<ISupabaseStorage>().Object,
        new Mock<IUnitOfWork>().Object,
        new Mock<IUserRepository>().Object,
        db);

    private static (TestDbContext Db, Question Question) Seed()
    {
        var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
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

        var question = new Question
        {
            QuestionId = Guid.NewGuid(),
            Title = "Question 1",
            Content = "Content",
            Point = 4m,
            PaperSetId = paperSet.PaperSetId,
            CreatedDay = now,
            UpdatedDay = now
        };

        question.Criteria = new List<QuestionCriteria>
        {
            new() { Criteria = "Requirement completeness", Point = 2m, QuestionId = question.QuestionId, Question = question },
            new() { Criteria = "Diagram correctness", Point = 2m, QuestionId = question.QuestionId, Question = question }
        };

        db.PaperSets.Add(paperSet);
        db.Questions.Add(question);
        db.SaveChanges();

        return (db, question);
    }

    [Fact]
    public async Task UpdateQuestionCriteriaAsync_CriteriaTotalTheQuestionPoint_ReplacesTheStoredCriteria()
    {
        var (db, question) = Seed();
        using var _db = db;
        var service = CreateService(db);

        var result = await service.UpdateQuestionCriteriaAsync(
            question.QuestionId,
            new UpdateQuestionCriteriaRequest
            {
                Criteria = [new QuestionCriteriaInput { Criteria = "Whole answer", Point = 4m }]
            });

        Assert.True(result.IsSuccess, result.Error);
        Assert.Single(result.Data!.Criteria);
        Assert.Equal(4m, result.Data.Criteria[0].Point);

        var stored = db.QuestionCriteria.AsNoTracking()
            .Where(criteria => criteria.QuestionId == question.QuestionId)
            .ToList();
        Assert.Single(stored);
        Assert.Equal("Whole answer", stored[0].Criteria);
    }

    [Fact]
    public async Task UpdateQuestionCriteriaAsync_CriteriaDoNotTotalTheQuestionPoint_IsRejected()
    {
        var (db, question) = Seed();
        using var _db = db;
        var service = CreateService(db);

        var result = await service.UpdateQuestionCriteriaAsync(
            question.QuestionId,
            new UpdateQuestionCriteriaRequest
            {
                Criteria = [new QuestionCriteriaInput { Criteria = "Partial answer", Point = 3m }]
            });

        Assert.False(result.IsSuccess);
        Assert.Equal("RUBRIC_SCORE_MISMATCH", result.ErrorCode);
        Assert.Equal(
            2,
            db.QuestionCriteria.AsNoTracking().Count(criteria => criteria.QuestionId == question.QuestionId));
    }

    [Fact]
    public async Task UpdateQuestionCriteriaAsync_BlankDescription_IsRejected()
    {
        var (db, question) = Seed();
        using var _db = db;
        var service = CreateService(db);

        var result = await service.UpdateQuestionCriteriaAsync(
            question.QuestionId,
            new UpdateQuestionCriteriaRequest
            {
                Criteria = [new QuestionCriteriaInput { Criteria = "   ", Point = 4m }]
            });

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_QUESTION_CRITERIA", result.ErrorCode);
    }
}
