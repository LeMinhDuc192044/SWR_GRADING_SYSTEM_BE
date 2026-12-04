using Application.Common.Interfaces;
using Application.Interfaces;
using Application.Services;
using Application.UnitTests.Helpers;
using Domain.Entities;
using Domain.Enums;
using Moq;

namespace Application.UnitTests;

public class SemesterOverviewTests
{
    [Fact]
    public async Task GetWithExaminationsAsync_NestsExaminationsAndSessionsUnderTheirSemester()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());

        var earlier = new Semester
        {
            SemesterCode = "FA26",
            Name = "Fall 2026",
            StartDate = new DateOnly(2026, 9, 1),
            EndDate = new DateOnly(2026, 12, 31),
            Status = SemesterStatus.Active,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var later = new Semester
        {
            SemesterCode = "SP27",
            Name = "Spring 2027",
            StartDate = new DateOnly(2027, 1, 1),
            EndDate = new DateOnly(2027, 4, 30),
            Status = SemesterStatus.Active,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        // Seeded out of order on purpose: the response orders semesters and examinations by date.
        var laterExam = new Examination
        {
            SemesterId = earlier.SemesterId,
            Name = "Second examination",
            StartDate = new DateOnly(2026, 11, 10),
            EndDate = new DateOnly(2026, 11, 12),
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var earlierExam = new Examination
        {
            SemesterId = earlier.SemesterId,
            Name = "First examination",
            StartDate = new DateOnly(2026, 10, 1),
            EndDate = new DateOnly(2026, 10, 2),
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        db.Semesters.AddRange(earlier, later);
        db.Examinations.AddRange(laterExam, earlierExam);
        db.ExaminationSessions.AddRange(
            new ExaminationSession
            {
                ExaminationId = laterExam.ExaminationId,
                SemesterId = earlier.SemesterId,
                ExaminationCode = "SWR-AFTERNOON",
                StartDate = new DateOnly(2026, 11, 10),
                StartTime = new TimeOnly(13, 30),
                Status = ExaminationSessionStatus.SETUP,
                CreatedDay = DateTime.UtcNow,
                UpdatedDay = DateTime.UtcNow
            },
            new ExaminationSession
            {
                ExaminationId = laterExam.ExaminationId,
                SemesterId = earlier.SemesterId,
                ExaminationCode = "SWR-MORNING",
                StartDate = new DateOnly(2026, 11, 10),
                StartTime = new TimeOnly(7, 30),
                Status = ExaminationSessionStatus.SETUP,
                CreatedDay = DateTime.UtcNow,
                UpdatedDay = DateTime.UtcNow
            });
        await db.SaveChangesAsync();

        var service = new SemesterService(
            new Mock<ISemesterRepository>().Object,
            new Mock<IExaminationRepository>().Object,
            new Mock<IPaperSetRepository>().Object,
            new Mock<IUserRepository>().Object,
            db,
            new Mock<IUnitOfWork>().Object,
            new Mock<ISupabaseStorage>().Object);

        var result = await service.GetWithExaminationsAsync(new Application.Common.PagedRequest());
        var semesters = result.Items;

        Assert.Equal(2, semesters.Count);
        Assert.Equal(2, result.TotalCount);

        // Newest semester first; the empty one is still returned.
        Assert.Equal(later.SemesterId, semesters[0].SemesterId);
        Assert.Equal("SP27", semesters[0].SemesterCode);
        Assert.Empty(semesters[0].Examinations);

        var fall = semesters[1];
        Assert.Equal(earlier.SemesterId, fall.SemesterId);
        Assert.Equal("Fall 2026", fall.Name);
        Assert.Equal(new DateOnly(2026, 9, 1), fall.StartDate);
        Assert.Equal(new DateOnly(2026, 12, 31), fall.EndDate);

        Assert.Equal(2, fall.Examinations.Count);
        Assert.Equal("First examination", fall.Examinations[0].Name);
        Assert.Equal(new DateOnly(2026, 10, 1), fall.Examinations[0].StartDate);
        Assert.Equal(new DateOnly(2026, 10, 2), fall.Examinations[0].EndDate);
        Assert.Empty(fall.Examinations[0].Sessions);

        var second = fall.Examinations[1];
        Assert.Equal("Second examination", second.Name);
        Assert.Equal(2, second.Sessions.Count);

        // Sessions are ordered by date and start time.
        Assert.Equal("SWR-MORNING", second.Sessions[0].ExaminationCode);
        Assert.Equal(new TimeOnly(7, 30), second.Sessions[0].StartTime);
        Assert.Equal(new DateOnly(2026, 11, 10), second.Sessions[0].StartDate);
        Assert.Equal("SWR-AFTERNOON", second.Sessions[1].ExaminationCode);
        Assert.Equal(new TimeOnly(13, 30), second.Sessions[1].StartTime);

        var secondPage = await service.GetWithExaminationsAsync(
            new Application.Common.PagedRequest { Page = 2, PageSize = 1 });
        Assert.Equal(2, secondPage.TotalCount);
        Assert.Equal(2, secondPage.Page);
        Assert.Equal(1, secondPage.PageSize);
        Assert.Single(secondPage.Items);
        Assert.Equal("FA26", secondPage.Items[0].SemesterCode);
        Assert.Equal(2, secondPage.Items[0].Examinations.Count);
    }
}
