using System.Linq.Expressions;
using Application.Common;
using Application.Interfaces;
using Application.Services;
using Application.UnitTests.Helpers;
using Domain.Entities;
using Domain.Enums;
using Moq;
using Xunit;

namespace Application.UnitTests;

public class SemesterAndExaminationFilterTests
{
    [Fact]
    public async Task SemesterGetPagedAsync_SupportsSortByAndSortOrder()
    {
        var semesters = new List<Semester>
        {
            new()
            {
                SemesterId = Guid.NewGuid(),
                SemesterCode = "SP26",
                Name = "Spring 2026",
                StartDate = new DateOnly(2026, 1, 5),
                EndDate = new DateOnly(2026, 4, 30),
                Status = SemesterStatus.Closed
            },
            new()
            {
                SemesterId = Guid.NewGuid(),
                SemesterCode = "FA26",
                Name = "Fall 2026",
                StartDate = new DateOnly(2026, 9, 1),
                EndDate = new DateOnly(2026, 12, 31),
                Status = SemesterStatus.Active
            },
            new()
            {
                SemesterId = Guid.NewGuid(),
                SemesterCode = "SU26",
                Name = "Summer 2026",
                StartDate = new DateOnly(2026, 5, 4),
                EndDate = new DateOnly(2026, 8, 28),
                Status = SemesterStatus.Closed
            }
        };

        var semesterRepo = new Mock<ISemesterRepository>();
        semesterRepo.Setup(r => r.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync(semesters);

        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var service = new SemesterService(
            semesterRepo.Object,
            Mock.Of<IExaminationRepository>(),
            Mock.Of<IPaperSetRepository>(),
            Mock.Of<IUserRepository>(),
            db,
            Mock.Of<IUnitOfWork>(),
            Mock.Of<ISupabaseStorage>());

        // Default: StartDate desc -> FA26, SU26, SP26
        var defaultPage = await service.GetPagedAsync(new PagedRequest());
        Assert.Equal(["FA26", "SU26", "SP26"], defaultPage.Items.Select(x => x.SemesterCode).ToArray());

        // Sort by semesterCode asc -> FA26, SP26, SU26
        var codeAsc = await service.GetPagedAsync(new PagedRequest(), sortBy: "semesterCode", sortOrder: "asc");
        Assert.Equal(["FA26", "SP26", "SU26"], codeAsc.Items.Select(x => x.SemesterCode).ToArray());

        // Sort by startDate asc -> SP26, SU26, FA26
        var dateAsc = await service.GetPagedAsync(new PagedRequest(), sortBy: "startDate", sortOrder: "asc");
        Assert.Equal(["SP26", "SU26", "FA26"], dateAsc.Items.Select(x => x.SemesterCode).ToArray());
    }

    [Fact]
    public async Task ExaminationGetPagedAsync_FiltersBySemesterId()
    {
        var sem1 = Guid.NewGuid();
        var sem2 = Guid.NewGuid();

        var exams = new List<Examination>
        {
            new()
            {
                ExaminationId = Guid.NewGuid(),
                Name = "PE Fall",
                SemesterId = sem1,
                StartDate = new DateOnly(2026, 11, 1),
                EndDate = new DateOnly(2026, 11, 15),
                ExaminationType = ExaminationType.PE,
                Status = ExaminationStatus.Ongoing,
                PaperSets = []
            },
            new()
            {
                ExaminationId = Guid.NewGuid(),
                Name = "FE Fall",
                SemesterId = sem1,
                StartDate = new DateOnly(2026, 12, 1),
                EndDate = new DateOnly(2026, 12, 10),
                ExaminationType = ExaminationType.PE,
                Status = ExaminationStatus.Ongoing,
                PaperSets = []
            },
            new()
            {
                ExaminationId = Guid.NewGuid(),
                Name = "PE Summer",
                SemesterId = sem2,
                StartDate = new DateOnly(2026, 8, 1),
                EndDate = new DateOnly(2026, 8, 10),
                ExaminationType = ExaminationType.PE,
                Status = ExaminationStatus.Closed,
                PaperSets = []
            }
        };

        var examRepo = new Mock<IExaminationRepository>();
        examRepo.Setup(r => r.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync(exams);

        var paperSetRepo = new Mock<IPaperSetRepository>();
        paperSetRepo.Setup(r => r.FindAsync(It.IsAny<Expression<Func<PaperSet, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var service = new ExaminationService(
            examRepo.Object,
            Mock.Of<ISemesterRepository>(),
            paperSetRepo.Object,
            Mock.Of<IUnitOfWork>(),
            db);

        var all = await service.GetPagedAsync(new PagedRequest());
        Assert.Equal(3, all.TotalCount);

        var filtered = await service.GetPagedAsync(new PagedRequest(), semesterId: sem1);
        Assert.Equal(2, filtered.TotalCount);
        Assert.Equal(["FE Fall", "PE Fall"], filtered.Items.Select(x => x.Name).ToArray());
    }
}
