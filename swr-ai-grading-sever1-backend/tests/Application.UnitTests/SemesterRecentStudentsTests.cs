using Application.Common;
using Application.Common.Interfaces;
using Application.DTOs.Semesters;
using Application.Interfaces;
using Application.Services;
using Application.UnitTests.Helpers;
using Domain.Entities;
using Domain.Enums;
using Moq;

namespace Application.UnitTests;

public class SemesterRecentStudentsTests
{
    private static SemesterService CreateService(TestDbContext db, ISemesterRepository? repository = null)
        => new(
            repository ?? new Mock<ISemesterRepository>().Object,
            new Mock<IExaminationRepository>().Object,
            new Mock<IPaperSetRepository>().Object,
            new Mock<IUserRepository>().Object,
            db,
            new Mock<IUnitOfWork>().Object,
            new Mock<ISupabaseStorage>().Object);

    private static Semester CreateSemester(string code, DateOnly startDate, DateOnly endDate) => new()
    {
        SemesterId = Guid.NewGuid(),
        SemesterCode = code,
        Name = "Semester " + code,
        StartDate = startDate,
        EndDate = endDate,
        Status = SemesterStatus.Upcoming,
        CreatedDay = DateTime.UtcNow,
        UpdatedDay = DateTime.UtcNow
    };

    [Fact]
    public async Task CreateAsync_StartDateInPast_IsRejected()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var today = VietnamTime.Today;
        var pastStart = today.AddDays(-10);

        var result = await CreateService(db).CreateAsync(new CreateSemesterRequest
        {
            SemesterCode = $"FA{pastStart.Year % 100:00}",
            Name = "Fall Past",
            StartDate = pastStart,
            EndDate = today.AddDays(30),
            Status = SemesterStatus.Upcoming
        });

        Assert.False(result.IsSuccess);
        Assert.Equal("SEMESTER_START_DATE_IN_PAST", result.ErrorCode);
    }

    [Fact]
    public async Task CreateAsync_StartDateToday_Succeeds()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var today = VietnamTime.Today;

        var repository = new Mock<ISemesterRepository>();
        repository.Setup(r => r.IsDateRangeOverlappingAsync(
                It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        repository.Setup(r => r.IsCodeExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var service = new SemesterService(
            repository.Object,
            new Mock<IExaminationRepository>().Object,
            new Mock<IPaperSetRepository>().Object,
            new Mock<IUserRepository>().Object,
            db,
            unitOfWork.Object,
            new Mock<ISupabaseStorage>().Object);

        var result = await service.CreateAsync(new CreateSemesterRequest
        {
            SemesterCode = $"FA{today.Year % 100:00}",
            Name = "Fall Now",
            StartDate = today,
            EndDate = today.AddDays(30),
            Status = SemesterStatus.Upcoming
        });

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.Error}");
        Assert.Equal(today, result.Data!.StartDate);
    }

    [Fact]
    public async Task GetStudentsAsync_ReturnsPagedStudentsWithMonitorAndSupportsSearch()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var today = VietnamTime.Today;
        var semester = CreateSemester("FA00", today, today.AddDays(30));
        var monitor = new Staff
        {
            Id = Guid.NewGuid(),
            StaffCode = "MON001",
            FullName = "Monitor One",
            Email = "monitor@fpt.edu.vn",
            Role = UserRole.Monitor,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };
        var studentOne = new Student
        {
            Id = Guid.NewGuid(),
            StudentCode = "SE160001",
            FullName = "Student One",
            Email = "se160001@fpt.edu.vn",
            Major = "SE",
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };
        var studentTwo = new Student
        {
            Id = Guid.NewGuid(),
            StudentCode = "SE160002",
            FullName = "Student Two",
            Email = "se160002@fpt.edu.vn",
            Major = "SE",
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        db.Semesters.Add(semester);
        db.Staff.Add(monitor);
        db.Students.AddRange(studentOne, studentTwo);
        db.StudentSemesters.AddRange(
            new StudentSemester { StudentId = studentOne.Id, SemesterId = semester.SemesterId, StaffId = monitor.Id },
            new StudentSemester { StudentId = studentTwo.Id, SemesterId = semester.SemesterId, StaffId = monitor.Id });
        await db.SaveChangesAsync();

        var service = CreateService(db);

        var page1 = await service.GetStudentsAsync(semester.SemesterId, new PagedRequest { Page = 1, PageSize = 1 });
        Assert.True(page1.IsSuccess, $"{page1.ErrorCode}: {page1.Error}");
        Assert.Equal(2, page1.Data!.TotalCount);
        var first = Assert.Single(page1.Data.Items);
        Assert.Equal("SE160001", first.StudentCode);
        Assert.Equal("Student One", first.FullName);
        Assert.Equal("Monitor One", first.LecturerName);
        Assert.Equal("MON001", first.LecturerCode);

        var page2 = await service.GetStudentsAsync(semester.SemesterId, new PagedRequest { Page = 2, PageSize = 1 });
        Assert.Equal("SE160002", Assert.Single(page2.Data!.Items).StudentCode);

        var search = await service.GetStudentsAsync(semester.SemesterId, new PagedRequest(), "two");
        Assert.Equal("SE160002", Assert.Single(search.Data!.Items).StudentCode);

        var missing = await service.GetStudentsAsync(Guid.NewGuid(), new PagedRequest());
        Assert.False(missing.IsSuccess);
        Assert.Equal("SEMESTER_NOT_FOUND", missing.ErrorCode);
    }
}
