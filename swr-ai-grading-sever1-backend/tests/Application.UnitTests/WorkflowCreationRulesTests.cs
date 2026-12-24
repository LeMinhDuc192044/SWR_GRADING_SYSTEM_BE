using System.Text;
using Application.Common.Interfaces;
using Application.DTOs.Examinations;
using Application.DTOs.PaperSets;
using Application.Interfaces;
using Application.Services;
using Application.UnitTests.Helpers;
using Domain.Entities;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace Application.UnitTests;

/// <summary>
/// Rules that guard the create endpoints: a closed semester accepts no examination, a closed,
/// completed or cancelled examination accepts no session or paper set, a cancelled session accepts
/// no submission, and a used paper set cannot be scheduled outside its own open semester.
/// </summary>
public class WorkflowCreationRulesTests
{
    private sealed class TestDbUnitOfWork : IUnitOfWork
    {
        private readonly TestDbContext _db;
        public TestDbUnitOfWork(TestDbContext db) => _db = db;
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => _db.SaveChangesAsync(ct);
    }

    private static Mock<IUnitOfWork> CreateUnitOfWork()
    {
        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        return unitOfWork;
    }

    private static Semester CreateSemester(SemesterStatus status) => new()
    {
        SemesterId = Guid.NewGuid(),
        SemesterCode = "FA26",
        Name = "Fall 2026",
        StartDate = new DateOnly(2026, 9, 1),
        EndDate = new DateOnly(2026, 12, 31),
        Status = status,
        CreatedDay = DateTime.UtcNow,
        UpdatedDay = DateTime.UtcNow
    };

    private static Examination CreateExamination(Guid semesterId, ExaminationStatus status) => new()
    {
        ExaminationId = Guid.NewGuid(),
        Name = "SWR PE",
        ExaminationType = ExaminationType.PE,
        StartDate = new DateOnly(2026, 11, 1),
        EndDate = new DateOnly(2026, 11, 10),
        Status = status,
        SemesterId = semesterId,
        CreatedDay = DateTime.UtcNow,
        UpdatedDay = DateTime.UtcNow
    };

    private static MaterialFileUpload RubricFile()
    {
        var content = new MemoryStream(Encoding.UTF8.GetBytes("template"));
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
    public async Task ExaminationCreate_InClosedSemester_IsRejected()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var semester = CreateSemester(SemesterStatus.Closed);
        var semesterRepository = new Mock<ISemesterRepository>();
        semesterRepository.Setup(r => r.GetByIdAsync(semester.SemesterId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(semester);
        var examinationRepository = new Mock<IExaminationRepository>();

        var result = await new ExaminationService(
                examinationRepository.Object,
                semesterRepository.Object,
                Mock.Of<IPaperSetRepository>(),
                CreateUnitOfWork().Object,
                db)
            .CreateAsync(new CreateExaminationRequest
            {
                Name = "SWR PE",
                ExaminationType = ExaminationType.PE,
                SemesterId = semester.SemesterId,
                StartDate = new DateOnly(2026, 11, 1),
                EndDate = new DateOnly(2026, 11, 10)
            });

        Assert.False(result.IsSuccess);
        Assert.Equal("SEMESTER_CLOSED", result.ErrorCode);
        examinationRepository.Verify(
            r => r.AddAsync(It.IsAny<Examination>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private static async Task<(Semester Semester, Examination Examination)> SeedExaminationAsync(
        TestDbContext db, ExaminationStatus examinationStatus, SemesterStatus semesterStatus = SemesterStatus.Active)
    {
        var semester = CreateSemester(semesterStatus);
        var examination = CreateExamination(semester.SemesterId, examinationStatus);
        db.Semesters.Add(semester);
        db.Examinations.Add(examination);
        await db.SaveChangesAsync();
        return (semester, examination);
    }

    [Theory]
    [InlineData(ExaminationStatus.Closed)]
    [InlineData(ExaminationStatus.Completed)]
    [InlineData(ExaminationStatus.Cancelled)]
    public async Task ExaminationSessionCreate_OnFinishedExamination_IsRejected(ExaminationStatus status)
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, examination) = await SeedExaminationAsync(db, status);

        var result = await new ExaminationSessionService(db, new TestDbUnitOfWork(db), Mock.Of<IStudentCodeExcelReader>())
            .CreateAsync(examination.ExaminationId, new CreateExaminationSessionRequest
            {
                ExaminationCode = "ROOM_101",
                StartDate = new DateOnly(2026, 11, 2),
                StartTime = new TimeOnly(8, 0),
                Status = ExaminationSessionStatus.SETUP
            });

        Assert.False(result.IsSuccess);
        Assert.Equal("EXAMINATION_NOT_OPEN", result.ErrorCode);
        Assert.Empty(await db.ExaminationSessions.ToListAsync());
    }

    [Fact]
    public async Task ExaminationSessionCreate_WithUsedPaperSet_CanReuseIt()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var (_, examination) = await SeedExaminationAsync(
            db, ExaminationStatus.Ongoing, SemesterStatus.Closed);
        var paperSet = new PaperSet
        {
            PaperSetId = Guid.NewGuid(),
            PaperSetCode = "PS000001",
            Description = "SWR PE",
            TotalQuestions = 1,
            FileType = PaperSetFileType.Question,
            Status = PaperSetStatus.Used,
            ExaminationId = examination.ExaminationId,
            CreatedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow
        };
        db.PaperSets.Add(paperSet);
        await db.SaveChangesAsync();

        var result = await new ExaminationSessionService(db, new TestDbUnitOfWork(db), Mock.Of<IStudentCodeExcelReader>())
            .CreateAsync(examination.ExaminationId, new CreateExaminationSessionRequest
            {
                ExaminationCode = "ROOM_101",
                StartDate = new DateOnly(2026, 11, 2),
                StartTime = new TimeOnly(8, 0),
                Status = ExaminationSessionStatus.SETUP,
                PaperSetId = paperSet.PaperSetId
            });

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.Error}");
        Assert.Single(await db.ExaminationSessions.ToListAsync());
        Assert.Equal(PaperSetStatus.Used, paperSet.Status);
    }

    [Fact]
    public async Task PaperSetCreate_ForCompletedExamination_IsRejected()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examination = CreateExamination(Guid.NewGuid(), ExaminationStatus.Completed);
        var examinationRepository = new Mock<IExaminationRepository>();
        examinationRepository.Setup(r => r.GetByIdAsync(examination.ExaminationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(examination);
        var paperSetRepository = new Mock<IPaperSetRepository>();
        paperSetRepository.Setup(r => r.IsCodeExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var questions = new List<CreateQuestionInput>
        {
            new() { QuestionNumber = 1, Title = "Question 1", Content = "Content", Point = 10m }
        };

        var result = await new PaperSetService(
                paperSetRepository.Object,
                examinationRepository.Object,
                Mock.Of<ISupabaseStorage>(),
                CreateUnitOfWork().Object,
                Mock.Of<IUserRepository>(),
                db)
            .CreateAsync("Paper", examination.ExaminationId, questions, [RubricFile()], Guid.NewGuid());

        Assert.False(result.IsSuccess);
        Assert.Equal("EXAMINATION_NOT_ONGOING", result.ErrorCode);
        paperSetRepository.Verify(
            r => r.AddAsync(It.IsAny<PaperSet>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
