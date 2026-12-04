using Application.Common.Interfaces;
using Application.Interfaces;
using Application.Services;
using Application.UnitTests.Helpers;
using ClosedXML.Excel;
using Domain.Entities;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace Application.UnitTests;

public class SemesterStudentImportPreviewTests
{
    private static Stream BuildWorkbook(params (string StudentCode, string StaffCode)[] rows)
    {
        using var workbook = new XLWorkbook();
        var worksheet = workbook.Worksheets.Add("Students");
        worksheet.Cell(1, 1).Value = "Student Code (*)";
        worksheet.Cell(1, 2).Value = "Staff Code (*)";
        for (var index = 0; index < rows.Length; index++)
        {
            worksheet.Cell(index + 2, 1).Value = rows[index].StudentCode;
            worksheet.Cell(index + 2, 2).Value = rows[index].StaffCode;
        }

        var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return stream;
    }

    [Fact]
    public async Task PreviewStudentsFromExcelAsync_ReportsRowsWithoutEnrollingAnyone()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());

        var semester = new Semester
        {
            SemesterId = Guid.NewGuid(),
            SemesterCode = "FA26",
            Name = "Fall 2026",
            StartDate = new DateOnly(2026, 9, 1),
            EndDate = new DateOnly(2026, 12, 31),
            Status = SemesterStatus.Active,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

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

        var student = new Student
        {
            Id = Guid.NewGuid(),
            StudentCode = "SE160001",
            FullName = "Student One",
            Email = "se160001@fpt.edu.vn",
            Major = "SE",
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        db.Semesters.Add(semester);
        db.Staff.Add(monitor);
        db.Students.Add(student);
        await db.SaveChangesAsync();

        var semesterRepository = new Mock<ISemesterRepository>();
        semesterRepository
            .Setup(r => r.GetByIdAsync(semester.SemesterId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(semester);

        var service = new SemesterService(
            semesterRepository.Object,
            new Mock<IExaminationRepository>().Object,
            new Mock<IPaperSetRepository>().Object,
            new Mock<IUserRepository>().Object,
            db,
            new Mock<IUnitOfWork>().Object,
            new Mock<ISupabaseStorage>().Object);

        using var stream = BuildWorkbook(
            ("SE160001", "MON001"),
            ("SE999999", "MON001"),
            ("SE160001", "MON001"));

        var result = await service.PreviewStudentsFromExcelAsync(semester.SemesterId, stream);

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.Error}");
        var preview = result.Data!;
        Assert.True(preview.IsPreview);
        Assert.Equal(3, preview.TotalRows);
        Assert.Equal(1, preview.SuccessCount);
        Assert.Equal(2, preview.FailureCount);
        Assert.Equal(2, preview.Errors.Count);

        var importable = Assert.Single(preview.ImportedStudents);
        Assert.Equal("SE160001", importable.StudentCode);
        Assert.Equal("Student One", importable.FullName);
        Assert.Equal("Monitor One", importable.LecturerName);

        // A preview writes nothing.
        Assert.Equal(0, await db.StudentSemesters.CountAsync());
    }
}
