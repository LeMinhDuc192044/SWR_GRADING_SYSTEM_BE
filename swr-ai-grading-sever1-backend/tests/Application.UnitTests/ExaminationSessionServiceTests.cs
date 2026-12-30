using Application.Common.Interfaces;
using Application.DTOs.Examinations;
using Application.Interfaces;
using Application.Services;
using Application.UnitTests.Helpers;
using Domain.Entities;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace Application.UnitTests;

public class ExaminationSessionServiceTests
{
    private sealed class TestDbUnitOfWork : IUnitOfWork
    {
        private readonly TestDbContext _db;
        public TestDbUnitOfWork(TestDbContext db) => _db = db;
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => _db.SaveChangesAsync(ct);
    }

    private static ExaminationSessionService CreateService(
        TestDbContext db, IReadOnlyList<StudentCodeRow>? excelRows = null)
    {
        var reader = new Mock<IStudentCodeExcelReader>();
        if (excelRows is not null)
            reader.Setup(r => r.Read(It.IsAny<Stream>())).Returns(excelRows);

        return new ExaminationSessionService(db, new TestDbUnitOfWork(db), reader.Object);
    }

    private static Student CreateStudent(string studentCode) => new()
    {
        Id = Guid.NewGuid(),
        StudentCode = studentCode,
        FullName = $"Student {studentCode}",
        Email = $"{studentCode}@fpt.edu.vn",
        Major = "SE",
        IsActive = true,
        IsDeleted = false,
        CreatedDay = DateTime.UtcNow,
        UpdatedDay = DateTime.UtcNow
    };

    // Seeds one student enrolled in the examination's semester and one enrolled in another semester.
    private static async Task<(Guid EnrolledId, Guid OutsideId)> SeedStudentsAsync(
        TestDbContext db, Guid examinationId)
    {
        var semesterId = await db.Examinations
            .Where(e => e.ExaminationId == examinationId)
            .Select(e => e.SemesterId)
            .SingleAsync();

        var otherSemester = new Semester
        {
            SemesterId = Guid.NewGuid(),
            SemesterCode = "SU26",
            Name = "Semester SU26",
            StartDate = new DateOnly(2026, 5, 1),
            EndDate = new DateOnly(2026, 8, 31),
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow,
            Status = SemesterStatus.Active
        };
        var enrolled = CreateStudent("SE180001");
        var outside = CreateStudent("SE180002");

        db.Semesters.Add(otherSemester);
        db.Students.AddRange(enrolled, outside);
        db.StudentSemesters.AddRange(
            new StudentSemester { StudentId = enrolled.Id, SemesterId = semesterId, StaffId = Guid.NewGuid() },
            new StudentSemester { StudentId = outside.Id, SemesterId = otherSemester.SemesterId, StaffId = Guid.NewGuid() });
        await db.SaveChangesAsync();

        return (enrolled.Id, outside.Id);
    }

    // Seeds a semester with one examination that already has a session at 08:00 on 02/11/2026.
    private static async Task<Guid> SeedExaminationAsync(
        TestDbContext db,
        string semesterCode = "FA26",
        string examinationName = "SWR PE",
        bool withFirstSession = true)
    {
        var semester = new Semester
        {
            SemesterId = Guid.NewGuid(),
            SemesterCode = semesterCode,
            Name = $"Semester {semesterCode}",
            StartDate = new DateOnly(2026, 9, 1),
            EndDate = new DateOnly(2026, 12, 31),
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow,
            Status = SemesterStatus.Active
        };
        var examination = new Examination
        {
            ExaminationId = Guid.NewGuid(),
            Name = examinationName,
            ExaminationType = ExaminationType.PE,
            StartDate = new DateOnly(2026, 11, 1),
            EndDate = new DateOnly(2026, 11, 5),
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow,
            Status = ExaminationStatus.Ongoing,
            SemesterId = semester.SemesterId
        };

        db.Semesters.Add(semester);
        db.Examinations.Add(examination);
        if (withFirstSession)
        {
            db.ExaminationSessions.Add(new ExaminationSession
            {
                ExaminationSessionId = Guid.NewGuid(),
                ExaminationCode = "ROOM_101",
                StartDate = new DateOnly(2026, 11, 2),
                StartTime = new TimeOnly(8, 0),
                CreatedDay = DateTime.UtcNow,
                UpdatedDay = DateTime.UtcNow,
                Status = ExaminationSessionStatus.SETUP,
                SemesterId = semester.SemesterId,
                ExaminationId = examination.ExaminationId
            });
        }
        await db.SaveChangesAsync();

        return examination.ExaminationId;
    }

    private static CreateExaminationSessionRequest SessionRequest(DateOnly startDate, TimeOnly startTime, string code = "ROOM_102") => new()
    {
        ExaminationCode = code,
        StartDate = startDate,
        StartTime = startTime,
        Status = ExaminationSessionStatus.SETUP
    };

    [Fact]
    public async Task CreateAsync_SecondSessionSameDayWithEnoughGap_Succeeds()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);

        var result = await CreateService(db)
            .CreateAsync(examinationId, SessionRequest(new DateOnly(2026, 11, 2), new TimeOnly(10, 0)));

        Assert.True(result.IsSuccess);
        Assert.Equal(2, await db.ExaminationSessions.CountAsync());
    }

    [Fact]
    public async Task CreateAsync_SessionExactlyNinetyMinutesApart_Succeeds()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);

        var result = await CreateService(db)
            .CreateAsync(examinationId, SessionRequest(new DateOnly(2026, 11, 2), new TimeOnly(9, 30)));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task CreateAsync_SessionNinetyMinutesBeforeExistingOne_Succeeds()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);

        var result = await CreateService(db)
            .CreateAsync(examinationId, SessionRequest(new DateOnly(2026, 11, 2), new TimeOnly(6, 30)));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task CreateAsync_SessionWithinNinetyMinutesOfAnother_ReturnsConflict()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);

        // 08:00 -> 09:00 is only 60 minutes apart.
        var result = await CreateService(db)
            .CreateAsync(examinationId, SessionRequest(new DateOnly(2026, 11, 2), new TimeOnly(9, 0)));

        Assert.False(result.IsSuccess);
        Assert.Equal("SESSION_TIME_CONFLICT", result.ErrorCode);
        Assert.Equal(1, await db.ExaminationSessions.CountAsync());
    }

    [Fact]
    public async Task CreateAsync_SameTimeOnAnotherDay_Succeeds()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);

        var result = await CreateService(db)
            .CreateAsync(examinationId, SessionRequest(new DateOnly(2026, 11, 3), new TimeOnly(8, 0)));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task CreateAsync_SameDayInAnotherExamination_ReturnsDayConflict()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        await SeedExaminationAsync(db);
        var otherExaminationId = await SeedExaminationAsync(db, "FA27", "SWR RE", withFirstSession: false);

        var result = await CreateService(db)
            .CreateAsync(otherExaminationId, SessionRequest(new DateOnly(2026, 11, 2), new TimeOnly(8, 0)));

        Assert.False(result.IsSuccess);
        Assert.Equal("SESSION_DAY_CONFLICT", result.ErrorCode);
        Assert.Contains("SWR PE", result.Error);
        Assert.Equal(1, await db.ExaminationSessions.CountAsync());
    }

    [Fact]
    public async Task CreateAsync_AnotherExaminationOnAnotherDay_Succeeds()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        await SeedExaminationAsync(db);
        var otherExaminationId = await SeedExaminationAsync(db, "FA27", "SWR RE", withFirstSession: false);

        var result = await CreateService(db)
            .CreateAsync(otherExaminationId, SessionRequest(new DateOnly(2026, 11, 3), new TimeOnly(8, 0)));

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.Error}");
        Assert.Equal(2, await db.ExaminationSessions.CountAsync());
    }

    [Fact]
    public async Task UpdateAsync_MovingSessionOntoAnotherExaminationsDay_ReturnsDayConflict()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        await SeedExaminationAsync(db);
        var otherExaminationId = await SeedExaminationAsync(db, "FA27", "SWR RE", withFirstSession: false);
        var service = CreateService(db);

        var created = await service.CreateAsync(
            otherExaminationId, SessionRequest(new DateOnly(2026, 11, 4), new TimeOnly(8, 0)));
        Assert.True(created.IsSuccess, $"{created.ErrorCode}: {created.Error}");

        // 02/11/2026 already belongs to the first examination.
        var result = await service.UpdateAsync(
            otherExaminationId,
            created.Data!.ExaminationSessionId,
            new UpdateExaminationSessionRequest { StartDate = new DateOnly(2026, 11, 2) });

        Assert.False(result.IsSuccess);
        Assert.Equal("SESSION_DAY_CONFLICT", result.ErrorCode);

        var stored = await db.ExaminationSessions.SingleAsync(s => s.ExaminationSessionId == created.Data!.ExaminationSessionId);
        Assert.Equal(new DateOnly(2026, 11, 4), stored.StartDate);
    }

    [Fact]
    public async Task CreateAsync_StudentEnrolledInSemester_Succeeds()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);
        var (enrolledId, _) = await SeedStudentsAsync(db, examinationId);

        var request = SessionRequest(new DateOnly(2026, 11, 2), new TimeOnly(10, 0));
        request.StudentIds = [enrolledId];

        var result = await CreateService(db).CreateAsync(examinationId, request);

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.Error}");
        Assert.Equal(new[] { enrolledId }, result.Data!.StudentIds);
    }

    [Fact]
    public async Task CreateAsync_StudentNotEnrolledInSemester_ReturnsStudentNotInSemester()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);
        var (_, outsideId) = await SeedStudentsAsync(db, examinationId);

        var request = SessionRequest(new DateOnly(2026, 11, 2), new TimeOnly(10, 0));
        request.StudentIds = [outsideId];

        var result = await CreateService(db).CreateAsync(examinationId, request);

        Assert.False(result.IsSuccess);
        Assert.Equal("STUDENT_NOT_IN_SEMESTER", result.ErrorCode);
        Assert.Contains("SE180002", result.Error);
        Assert.Equal(1, await db.ExaminationSessions.CountAsync());
        Assert.Empty(await db.StudentExaminationSessions.ToListAsync());
    }

    [Fact]
    public async Task UpdateAsync_AddingStudentOutsideSemester_ReturnsStudentNotInSemester()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);
        var (enrolledId, outsideId) = await SeedStudentsAsync(db, examinationId);
        var sessionId = await db.ExaminationSessions.Select(s => s.ExaminationSessionId).SingleAsync();

        var result = await CreateService(db).UpdateAsync(
            examinationId, sessionId, new UpdateExaminationSessionRequest { StudentIds = [enrolledId, outsideId] });

        Assert.False(result.IsSuccess);
        Assert.Equal("STUDENT_NOT_IN_SEMESTER", result.ErrorCode);
        Assert.Empty(await db.StudentExaminationSessions.ToListAsync());
    }

    [Fact]
    public async Task AssignStudentsAsync_StudentNotEnrolledInSemester_ReturnsStudentNotInSemester()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);
        await SeedStudentsAsync(db, examinationId);
        var sessionId = await db.ExaminationSessions.Select(s => s.ExaminationSessionId).SingleAsync();

        var result = await CreateService(db).AssignStudentsAsync(
            sessionId, new AssignStudentsToExaminationSessionRequest { StudentCodes = ["SE180002"] });

        Assert.False(result.IsSuccess);
        Assert.Equal("STUDENT_NOT_IN_SEMESTER", result.ErrorCode);
        Assert.Contains("SE180002", result.Error);
        Assert.Empty(await db.StudentExaminationSessions.ToListAsync());
    }

    [Fact]
    public async Task AssignStudentsAsync_EnrolledStudent_AddsStudent()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);
        var (enrolledId, _) = await SeedStudentsAsync(db, examinationId);
        var sessionId = await db.ExaminationSessions.Select(s => s.ExaminationSessionId).SingleAsync();

        var result = await CreateService(db).AssignStudentsAsync(
            sessionId, new AssignStudentsToExaminationSessionRequest { StudentCodes = ["SE180001"] });

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.Error}");
        Assert.Equal(1, result.Data!.AddedCount);
        Assert.Equal(new[] { enrolledId }, result.Data.AddedStudentIds);
    }

    [Fact]
    public async Task CreateWithStudentExcelAsync_SkipsStudentOutsideSemester()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);
        await SeedStudentsAsync(db, examinationId);

        var service = CreateService(db,
        [
            new StudentCodeRow(2, "SE180001"),
            new StudentCodeRow(3, "SE180002")
        ]);

        var result = await service.CreateWithStudentExcelAsync(
            examinationId,
            SessionRequest(new DateOnly(2026, 11, 2), new TimeOnly(10, 0)),
            new MemoryStream());

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.Error}");
        Assert.Equal(1, result.Data!.ImportedStudents);
        var error = Assert.Single(result.Data.Errors.Items);
        Assert.Equal(3, error.Row);
        Assert.Equal("SE180002", error.StudentCode);
        Assert.Contains("not enrolled in the semester", error.Message);
        Assert.Equal("SE180001", Assert.Single(result.Data.Students.Items).StudentCode);
    }

    [Fact]
    public async Task PreviewWithStudentExcelAsync_ReportsRowsWithoutCreatingSession()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db, withFirstSession: false);
        await SeedStudentsAsync(db, examinationId);

        var service = CreateService(db, [
            new StudentCodeRow(2, "SE180001"),
            new StudentCodeRow(3, "SE180002"),
            new StudentCodeRow(4, "SE180001")
        ]);

        var result = await service.PreviewWithStudentExcelAsync(examinationId, new MemoryStream());

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.Error}");
        var preview = result.Data!;
        Assert.Equal(examinationId, preview.ExaminationId);
        Assert.Equal(3, preview.TotalRows);

        var student = Assert.Single(preview.Students.Items);
        Assert.Equal(2, student.Row);
        Assert.Equal("SE180001", student.StudentCode);
        Assert.Equal("Student SE180001", student.FullName);

        Assert.Equal(2, preview.ErrorCount);
        Assert.Equal(1, preview.ValidStudentCount);
        Assert.Contains(preview.Errors.Items, e => e.Row == 3 && e.Message.Contains("not enrolled"));
        Assert.Contains(preview.Errors.Items, e => e.Row == 4 && e.Message.Contains("Duplicate"));

        // A preview writes nothing.
        Assert.Equal(0, await db.ExaminationSessions.CountAsync());
        Assert.Equal(0, await db.StudentExaminationSessions.CountAsync());
    }

    [Fact]
    public async Task UpdateAsync_MovingSessionWithinNinetyMinutesOfAnother_ReturnsConflict()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);
        var service = CreateService(db);

        // 10:30 is far enough from the seeded 08:00 session.
        var created = await service.CreateAsync(
            examinationId, SessionRequest(new DateOnly(2026, 11, 2), new TimeOnly(10, 30)));
        Assert.True(created.IsSuccess);

        // Moving it to 09:00 leaves only 60 minutes to the 08:00 session.
        var result = await service.UpdateAsync(
            examinationId,
            created.Data!.ExaminationSessionId,
            new UpdateExaminationSessionRequest { StartTime = new TimeOnly(9, 0) });

        Assert.False(result.IsSuccess);
        Assert.Equal("SESSION_TIME_CONFLICT", result.ErrorCode);

        var stored = await db.ExaminationSessions.SingleAsync(s => s.ExaminationSessionId == created.Data!.ExaminationSessionId);
        Assert.Equal(new TimeOnly(10, 30), stored.StartTime);
    }

    [Fact]
    public async Task UpdateAsync_MovingSessionNinetyMinutesAway_Succeeds()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);
        var service = CreateService(db);

        // 10:30 is far enough from the seeded 08:00 session.
        var created = await service.CreateAsync(
            examinationId, SessionRequest(new DateOnly(2026, 11, 2), new TimeOnly(10, 30)));
        Assert.True(created.IsSuccess);

        var result = await service.UpdateAsync(
            examinationId,
            created.Data!.ExaminationSessionId,
            new UpdateExaminationSessionRequest { StartTime = new TimeOnly(9, 30) });

        Assert.True(result.IsSuccess);
        Assert.Equal(new TimeOnly(9, 30), result.Data!.StartTime);
    }

    [Fact]
    public async Task GetMissingSubmissionsAsync_ReportsStudentsWithoutSubmission()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);
        var (enrolledId, _) = await SeedStudentsAsync(db, examinationId);

        var sessionId = await db.ExaminationSessions.Select(s => s.ExaminationSessionId).SingleAsync();
        var semesterId = await db.Examinations
            .Where(e => e.ExaminationId == examinationId)
            .Select(e => e.SemesterId)
            .SingleAsync();

        var missingStudent = CreateStudent("SE180003");
        db.Students.Add(missingStudent);
        db.StudentSemesters.Add(new StudentSemester
        {
            StudentId = missingStudent.Id,
            SemesterId = semesterId,
            StaffId = Guid.NewGuid()
        });
        db.StudentExaminationSessions.AddRange(
            new StudentExaminationSession { StudentId = enrolledId, ExaminationSessionId = sessionId },
            new StudentExaminationSession { StudentId = missingStudent.Id, ExaminationSessionId = sessionId });
        db.StudentSubmissions.Add(new StudentSubmission
        {
            SubmissionId = Guid.NewGuid(),
            FileSubmissions = "submission.pdf",
            StudentId = enrolledId,
            Status = SubmissionStatus.Submitted,
            CreatedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow,
            UploadedById = Guid.NewGuid(),
            ExaminationSessionId = sessionId
        });
        await db.SaveChangesAsync();

        var result = await CreateService(db).GetMissingSubmissionsAsync(sessionId);

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.Error}");
        var data = result.Data!;
        Assert.Equal(2, data.TotalStudents);
        Assert.Equal(1, data.SubmittedCount);
        Assert.Equal(1, data.MissingCount);
        Assert.Equal("ROOM_101", data.ExaminationCode);

        var missing = Assert.Single(data.MissingStudents);
        Assert.Equal("SE180003", missing.StudentCode);
        Assert.Null(missing.SubmissionId);
        Assert.Equal("SE180001", Assert.Single(data.SubmittedStudents).StudentCode);
    }

    [Fact]
    public async Task GetMissingSubmissionsAsync_UnknownSession_ReturnsNotFound()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());

        var result = await CreateService(db).GetMissingSubmissionsAsync(Guid.NewGuid());

        Assert.False(result.IsSuccess);
        Assert.Equal("EXAMINATION_SESSION_NOT_FOUND", result.ErrorCode);
    }

    [Fact]
    public async Task ImportStudentsFromExcelAsync_AddsEnrolledStudentAndReportsTheRest()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);
        var (enrolledId, _) = await SeedStudentsAsync(db, examinationId);

        var sessionId = await db.ExaminationSessions.Select(s => s.ExaminationSessionId).SingleAsync();
        var semesterId = await db.Examinations
            .Where(e => e.ExaminationId == examinationId)
            .Select(e => e.SemesterId)
            .SingleAsync();

        // This student is already on the roster.
        db.StudentExaminationSessions.Add(new StudentExaminationSession
        {
            StudentId = enrolledId,
            ExaminationSessionId = sessionId
        });

        var newStudent = CreateStudent("SE180004");
        db.Students.Add(newStudent);
        db.StudentSemesters.Add(new StudentSemester
        {
            StudentId = newStudent.Id,
            SemesterId = semesterId,
            StaffId = Guid.NewGuid()
        });
        await db.SaveChangesAsync();

        var service = CreateService(db,
        [
            new StudentCodeRow(2, "SE180004"),
            new StudentCodeRow(3, "SE180002"), // enrolled in another semester
            new StudentCodeRow(4, "SE180004"), // duplicate in the file
            new StudentCodeRow(5, "SE180001"), // already in the session
            new StudentCodeRow(6, "SE999999")  // does not exist
        ]);

        var result = await service.ImportStudentsFromExcelAsync(sessionId, new MemoryStream());

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.Error}");
        var data = result.Data!;
        Assert.Equal(sessionId, data.ExaminationSessionId);
        Assert.Equal(5, data.TotalRows);
        Assert.Equal(1, data.ImportedCount);
        Assert.Equal(4, data.SkippedCount);
        Assert.Equal(4, data.ErrorCount);
        Assert.Equal("SE180004", Assert.Single(data.ImportedStudents).StudentCode);

        var roster = await db.StudentExaminationSessions
            .Where(a => a.ExaminationSessionId == sessionId)
            .Select(a => a.StudentId)
            .ToListAsync();
        Assert.Equal(2, roster.Count);
        Assert.Contains(newStudent.Id, roster);
    }

    [Fact]
    public async Task CreateAsync_DuplicateExaminationCode_ReturnsDuplicateCode()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);

        var result = await CreateService(db)
            .CreateAsync(examinationId, SessionRequest(new DateOnly(2026, 11, 3), new TimeOnly(8, 0), "room_101"));

        Assert.False(result.IsSuccess);
        Assert.Equal("EXAMINATION_CODE_DUPLICATE", result.ErrorCode);
        Assert.Equal(1, await db.ExaminationSessions.CountAsync());
    }

    [Fact]
    public async Task UpdateAsync_DuplicateExaminationCode_ReturnsDuplicateCode()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);
        var service = CreateService(db);
        var created = await service.CreateAsync(
            examinationId, SessionRequest(new DateOnly(2026, 11, 3), new TimeOnly(8, 0)));
        Assert.True(created.IsSuccess, $"{created.ErrorCode}: {created.Error}");

        var result = await service.UpdateAsync(
            examinationId,
            created.Data!.ExaminationSessionId,
            new UpdateExaminationSessionRequest { ExaminationCode = "ROOM_101" });

        Assert.False(result.IsSuccess);
        Assert.Equal("EXAMINATION_CODE_DUPLICATE", result.ErrorCode);
    }

    [Fact]
    public async Task UpdateAsync_DuplicateCodeInAnotherExaminationWithPaddingOrCase_ReturnsDuplicateCode()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);
        var otherExaminationId = await SeedExaminationAsync(db, "FA27", "SWR RE", withFirstSession: false);
        var service = CreateService(db);
        var other = await service.CreateAsync(
            otherExaminationId, SessionRequest(new DateOnly(2026, 11, 3), new TimeOnly(8, 0), "ROOM_201"));
        Assert.True(other.IsSuccess, $"{other.ErrorCode}: {other.Error}");
        var created = await service.CreateAsync(
            examinationId, SessionRequest(new DateOnly(2026, 11, 4), new TimeOnly(8, 0)));
        Assert.True(created.IsSuccess, $"{created.ErrorCode}: {created.Error}");

        var result = await service.UpdateAsync(
            examinationId,
            created.Data!.ExaminationSessionId,
            new UpdateExaminationSessionRequest { ExaminationCode = "  room_201 " });

        Assert.False(result.IsSuccess);
        Assert.Equal("EXAMINATION_CODE_DUPLICATE", result.ErrorCode);
        var stored = await db.ExaminationSessions
            .SingleAsync(s => s.ExaminationSessionId == created.Data.ExaminationSessionId);
        Assert.Equal("ROOM_102", stored.ExaminationCode);
    }

    [Fact]
    public async Task UpdateAsync_DuplicateOfStoredCodeWithTrailingSpace_ReturnsDuplicateCode()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);
        db.ExaminationSessions.Add(new ExaminationSession
        {
            ExaminationSessionId = Guid.NewGuid(),
            ExaminationCode = "ROOM_301 ",
            StartDate = new DateOnly(2026, 11, 4),
            StartTime = new TimeOnly(8, 0),
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow,
            Status = ExaminationSessionStatus.SETUP,
            SemesterId = await db.Examinations
                .Where(e => e.ExaminationId == examinationId)
                .Select(e => e.SemesterId)
                .SingleAsync(),
            ExaminationId = examinationId
        });
        await db.SaveChangesAsync();
        var service = CreateService(db);
        var created = await service.CreateAsync(
            examinationId, SessionRequest(new DateOnly(2026, 11, 5), new TimeOnly(8, 0)));
        Assert.True(created.IsSuccess, $"{created.ErrorCode}: {created.Error}");

        var result = await service.UpdateAsync(
            examinationId,
            created.Data!.ExaminationSessionId,
            new UpdateExaminationSessionRequest { ExaminationCode = "room_301" });

        Assert.False(result.IsSuccess);
        Assert.Equal("EXAMINATION_CODE_DUPLICATE", result.ErrorCode);
    }

    [Fact]
    public async Task UpdateAsync_OwnCodeWithDifferentCaseAndPadding_IsAllowedAndTrimmed()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);
        var service = CreateService(db);
        var created = await service.CreateAsync(
            examinationId, SessionRequest(new DateOnly(2026, 11, 3), new TimeOnly(8, 0)));
        Assert.True(created.IsSuccess, $"{created.ErrorCode}: {created.Error}");

        var result = await service.UpdateAsync(
            examinationId,
            created.Data!.ExaminationSessionId,
            new UpdateExaminationSessionRequest { ExaminationCode = "  Room_102 " });

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.Error}");
        Assert.Equal("Room_102", result.Data!.ExaminationCode);
    }

    [Fact]
    public async Task CreateAsync_WithPaperSet_MarksPaperSetAsUsedAndCanBeReused()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);
        var otherExaminationId = await SeedExaminationAsync(db, "FA27", "SWR RE", withFirstSession: false);
        var paperSet = new PaperSet
        {
            PaperSetId = Guid.NewGuid(),
            PaperSetCode = "PS000001",
            Description = "SWR PE",
            TotalQuestions = 1,
            FileType = PaperSetFileType.Question,
            Status = PaperSetStatus.Ready,
            CreatedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow
        };
        db.PaperSets.Add(paperSet);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var first = SessionRequest(new DateOnly(2026, 11, 3), new TimeOnly(8, 0));
        first.PaperSetId = paperSet.PaperSetId;
        var firstResult = await service.CreateAsync(examinationId, first);

        Assert.True(firstResult.IsSuccess, $"{firstResult.ErrorCode}: {firstResult.Error}");
        Assert.Equal(PaperSetStatus.Used, paperSet.Status);

        // Another examination can choose the same paper set again.
        var second = SessionRequest(new DateOnly(2026, 11, 4), new TimeOnly(8, 0), "ROOM_202");
        second.PaperSetId = paperSet.PaperSetId;
        var secondResult = await service.CreateAsync(otherExaminationId, second);

        Assert.True(secondResult.IsSuccess, $"{secondResult.ErrorCode}: {secondResult.Error}");
        Assert.Equal(paperSet.PaperSetId, secondResult.Data!.PaperSetId);
        Assert.Equal(PaperSetStatus.Used, paperSet.Status);
    }

    [Fact]
    public async Task CreateWithStudentExcelAsync_SkipsStudentAlreadyInSessionOfExamination()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);
        var (enrolledId, _) = await SeedStudentsAsync(db, examinationId);
        var sessionId = await db.ExaminationSessions.Select(s => s.ExaminationSessionId).SingleAsync();
        var semesterId = await db.Examinations
            .Where(e => e.ExaminationId == examinationId)
            .Select(e => e.SemesterId)
            .SingleAsync();

        // This student already has a session in the same examination.
        db.StudentExaminationSessions.Add(new StudentExaminationSession
        {
            StudentId = enrolledId,
            ExaminationSessionId = sessionId
        });
        var otherStudent = CreateStudent("SE180005");
        db.Students.Add(otherStudent);
        db.StudentSemesters.Add(new StudentSemester
        {
            StudentId = otherStudent.Id,
            SemesterId = semesterId,
            StaffId = Guid.NewGuid()
        });
        await db.SaveChangesAsync();

        var service = CreateService(db,
        [
            new StudentCodeRow(2, "SE180001"),
            new StudentCodeRow(3, "SE180005")
        ]);

        var result = await service.CreateWithStudentExcelAsync(
            examinationId,
            SessionRequest(new DateOnly(2026, 11, 2), new TimeOnly(10, 0)),
            new MemoryStream());

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.Error}");
        Assert.Equal(1, result.Data!.ImportedStudents);
        var error = Assert.Single(result.Data.Errors.Items);
        Assert.Equal(2, error.Row);
        Assert.Equal("SE180001", error.StudentCode);
        Assert.Contains("already has an examination session in this examination", error.Message);
        Assert.Contains(otherStudent.Id, result.Data.Session.StudentIds);
        Assert.DoesNotContain(enrolledId, result.Data.Session.StudentIds);
    }

    [Fact]
    public async Task CreateWithStudentExcelAsync_PagesStudentsAndErrors()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);
        await SeedStudentsAsync(db, examinationId);

        var service = CreateService(db,
        [
            new StudentCodeRow(2, "SE180001"),
            new StudentCodeRow(3, "SE180002"),
            new StudentCodeRow(4, "SE999998"),
            new StudentCodeRow(5, "SE999999"),
            new StudentCodeRow(6, "SE999997")
        ]);

        var result = await service.CreateWithStudentExcelAsync(
            examinationId,
            SessionRequest(new DateOnly(2026, 11, 2), new TimeOnly(10, 0)),
            new MemoryStream(),
            paging: new Application.Common.PagedRequest { Page = 2, PageSize = 2 });

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.Error}");
        var data = result.Data!;
        Assert.Equal(1, data.Students.TotalCount);
        Assert.Empty(data.Students.Items);
        Assert.Equal(4, data.Errors.TotalCount);
        Assert.Equal(2, data.Errors.Page);
        Assert.Equal(2, data.Errors.PageSize);
        Assert.Equal(2, data.Errors.Items.Count);
        Assert.Equal(5, data.Errors.Items[0].Row);
        Assert.Equal("SE999999", data.Errors.Items[0].StudentCode);
    }

    [Fact]
    public async Task CreateWithStudentExcelAsync_PaperSetAlreadyHasSession_ReturnsPaperSetHasSession()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var examinationId = await SeedExaminationAsync(db);
        await SeedStudentsAsync(db, examinationId);
        var paperSet = new PaperSet
        {
            PaperSetId = Guid.NewGuid(),
            PaperSetCode = "PS000001",
            Description = "SWR PE",
            TotalQuestions = 1,
            FileType = PaperSetFileType.Question,
            Status = PaperSetStatus.Ready,
            CreatedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow
        };
        db.PaperSets.Add(paperSet);
        db.ExaminationSessions.Add(new ExaminationSession
        {
            ExaminationSessionId = Guid.NewGuid(),
            ExaminationCode = "ROOM_202",
            StartDate = new DateOnly(2026, 11, 3),
            StartTime = new TimeOnly(8, 0),
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow,
            Status = ExaminationSessionStatus.SETUP,
            SemesterId = await db.Examinations
                .Where(e => e.ExaminationId == examinationId)
                .Select(e => e.SemesterId)
                .SingleAsync(),
            ExaminationId = examinationId,
            PaperSetId = paperSet.PaperSetId
        });
        await db.SaveChangesAsync();

        var service = CreateService(db, [new StudentCodeRow(2, "SE180001")]);
        var request = SessionRequest(new DateOnly(2026, 11, 4), new TimeOnly(8, 0));
        request.PaperSetId = paperSet.PaperSetId;

        var result = await service.CreateWithStudentExcelAsync(examinationId, request, new MemoryStream());

        Assert.False(result.IsSuccess);
        Assert.Equal("PAPER_SET_HAS_SESSION", result.ErrorCode);
        Assert.Equal(2, await db.ExaminationSessions.CountAsync());
    }

    [Fact]
    public async Task ImportStudentsFromExcelAsync_EmptyFile_ReturnsEmptyError()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        await SeedExaminationAsync(db);
        var sessionId = await db.ExaminationSessions.Select(s => s.ExaminationSessionId).SingleAsync();

        var result = await CreateService(db, []).ImportStudentsFromExcelAsync(sessionId, new MemoryStream());

        Assert.False(result.IsSuccess);
        Assert.Equal("EXCEL_EMPTY", result.ErrorCode);
    }
}
