using System.Linq.Expressions;
using Application.DTOs.Examinations;
using Application.Interfaces;
using Application.Services;
using Application.UnitTests.Helpers;
using Domain.Entities;
using Domain.Enums;
using Moq;

namespace Application.UnitTests;

public class ExaminationServiceCurrentTests
{
    private readonly Mock<IExaminationRepository> _examinations = new();
    private readonly Mock<ISemesterRepository> _semesters = new();
    private readonly Mock<IPaperSetRepository> _paperSets = new();
    private readonly Mock<IUnitOfWork> _unitOfWork = new();
    private readonly Guid _semesterId = Guid.NewGuid();

    public ExaminationServiceCurrentTests()
    {
        _semesters.Setup(s => s.GetByIdAsync(_semesterId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Semester { SemesterId = _semesterId, SemesterCode = "FA26", Name = "Fall 2026" });
        _paperSets.Setup(p => p.FindAsync(It.IsAny<Expression<Func<PaperSet, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PaperSet>());
    }

    private ExaminationService CreateService() => new(
        _examinations.Object,
        _semesters.Object,
        _paperSets.Object,
        _unitOfWork.Object,
        TestDbContextFactory.Create(Guid.NewGuid().ToString()));

    private CreateExaminationRequest Request(string name = "PE SWR302") => new()
    {
        Name = name,
        ExaminationType = ExaminationType.PE,
        StartDate = new DateOnly(2026, 10, 15),
        SemesterId = _semesterId
    };

    private void VerifyNothingSaved() =>
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);

    [Fact]
    public async Task CreateAsync_ValidRequestWithPaperSet_CreatesExaminationAndMarksPaperSetUsed()
    {
        var paperSet = new PaperSet { PaperSetId = Guid.NewGuid(), Status = PaperSetStatus.Ready };
        _paperSets.Setup(p => p.GetByIdAsync(paperSet.PaperSetId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(paperSet);
        var request = Request("  PE SWR302  ");
        request.PaperSetIds = [paperSet.PaperSetId];

        var result = await CreateService().CreateAsync(request);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal("PE SWR302", result.Data!.Name);
        Assert.Equal(PaperSetStatus.Used, paperSet.Status);
        Assert.Equal(result.Data.ExaminationId, paperSet.ExaminationId);
        _examinations.Verify(e => e.AddAsync(It.IsAny<Examination>(), It.IsAny<CancellationToken>()), Times.Once);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateAsync_EmptyEndDate_UsesStartDate()
    {
        var result = await CreateService().CreateAsync(Request());

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(new DateOnly(2026, 10, 15), result.Data!.EndDate);
    }

    [Fact]
    public async Task CreateAsync_BlankName_ReturnsInvalidExamination()
    {
        var result = await CreateService().CreateAsync(Request("   "));

        Assert.Equal("INVALID_EXAMINATION", result.ErrorCode);
        VerifyNothingSaved();
    }

    [Fact]
    public async Task CreateAsync_UndefinedType_ReturnsInvalidExamination()
    {
        var request = Request();
        request.ExaminationType = (ExaminationType)99;

        var result = await CreateService().CreateAsync(request);

        Assert.Equal("INVALID_EXAMINATION", result.ErrorCode);
        VerifyNothingSaved();
    }

    [Fact]
    public async Task CreateAsync_UnknownSemester_ReturnsSemesterNotFound()
    {
        var request = Request();
        request.SemesterId = Guid.NewGuid();

        var result = await CreateService().CreateAsync(request);

        Assert.Equal("SEMESTER_NOT_FOUND", result.ErrorCode);
        VerifyNothingSaved();
    }

    [Fact]
    public async Task CreateAsync_UnknownPaperSet_ReturnsPaperSetNotFound()
    {
        var request = Request();
        request.PaperSetIds = [Guid.NewGuid()];

        var result = await CreateService().CreateAsync(request);

        Assert.Equal("PAPER_SET_NOT_FOUND", result.ErrorCode);
        VerifyNothingSaved();
    }

    [Fact]
    public async Task CreateAsync_EndDateWithinOneDayBeforeStart_ReturnsInvalidExamination()
    {
        var request = Request();
        request.EndDate = request.StartDate.AddDays(-1);

        var result = await CreateService().CreateAsync(request);

        Assert.Equal("INVALID_EXAMINATION", result.ErrorCode);
        VerifyNothingSaved();
    }
}
