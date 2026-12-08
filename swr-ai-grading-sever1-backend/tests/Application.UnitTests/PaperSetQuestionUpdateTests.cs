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

public class PaperSetQuestionUpdateTests
{
    private static PaperSetService CreateService(IApplicationDbContext db) => new(
        new Mock<IPaperSetRepository>().Object,
        new Mock<IExaminationRepository>().Object,
        new Mock<ISupabaseStorage>().Object,
        new Mock<IUnitOfWork>().Object,
        new Mock<IUserRepository>().Object,
        db);

    private static (TestDbContext Db, Question First, Question Second) Seed()
    {
        var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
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

        var first = new Question
        {
            QuestionId = Guid.NewGuid(),
            Title = "Question 1",
            Content = "Content 1",
            Point = 4m,
            PaperSetId = paperSet.PaperSetId,
            CreatedDay = now,
            UpdatedDay = now
        };

        var second = new Question
        {
            QuestionId = Guid.NewGuid(),
            Title = "Question 2",
            Content = "Content 2",
            Point = 6m,
            PaperSetId = paperSet.PaperSetId,
            CreatedDay = now,
            UpdatedDay = now
        };

        db.PaperSets.Add(paperSet);
        db.Questions.AddRange(first, second);
        db.SaveChanges();

        return (db, first, second);
    }

    [Fact]
    public async Task UpdateQuestionAsync_PointBreaksTheTenPointTotal_IsRejected()
    {
        var (db, first, _) = Seed();
        using var _db = db;
        var service = CreateService(db);

        var result = await service.UpdateQuestionAsync(
            first.QuestionId, new UpdateQuestionRequest { Point = 5m });

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_TOTAL_QUESTION_SCORE", result.ErrorCode);
        Assert.Equal(
            4m,
            db.Questions.AsNoTracking().Single(q => q.QuestionId == first.QuestionId).Point);
    }

    [Fact]
    public async Task UpdateQuestionAsync_TotalStaysAtTen_IsApplied()
    {
        var (db, first, _) = Seed();
        using var _db = db;
        var service = CreateService(db);

        var result = await service.UpdateQuestionAsync(
            first.QuestionId, new UpdateQuestionRequest { Title = "Question 1 renamed" });

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal("Question 1 renamed", result.Data!.Title);
        Assert.Equal(4m, result.Data.Point);

        var stored = db.Questions.AsNoTracking().Single(q => q.QuestionId == first.QuestionId);
        Assert.Equal("Question 1 renamed", stored.Title);
        Assert.Equal(4m, stored.Point);
    }
}
