using Application.Common.Interfaces;
using Application.Interfaces;
using Application.Services;
using Application.UnitTests.Helpers;
using ClosedXML.Excel;
using Domain.Entities;
using Moq;

namespace Application.UnitTests;

public class FailingRubricServiceTests
{
    [Fact]
    public async Task Upload_CreatesTheRubricAndOneCriteriaRowPerLine()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var uploader = AddStaff(db);
        await db.SaveChangesAsync();
        var storage = new Mock<ISupabaseStorage>();
        var service = new FailingRubricService(db, storage.Object, new FailingRubricExcelParser());

        var result = await service.UploadAsync(Workbook(), "Template compliance", uploader.Id);

        Assert.True(result.IsSuccess, result.Error);
        var rubric = Assert.Single(db.FailingRubrics.ToList());
        Assert.Equal("criteria.xlsx", rubric.FileName);
        Assert.Equal("Template compliance", rubric.FileDescription);
        Assert.Equal(1, rubric.Version);
        Assert.True(rubric.IsCurrent);
        Assert.Equal(uploader.Id, rubric.UploadedById);

        var criteria = db.FailingCriteria.OrderBy(row => row.Code).ToList();
        Assert.Equal(2, criteria.Count);
        Assert.All(criteria, row => Assert.Equal(rubric.FailingRubricId, row.FailingRubricId));
        Assert.Equal("FC-01", criteria[0].Code);
        Assert.Equal("Q1 - Cover page", criteria[0].Area);
        Assert.Equal("Missing project name.", criteria[0].FailingDescription);
        Assert.Equal("Fail Q1", criteria[0].Consequence);
        Assert.Equal("FC-02", criteria[1].Code);
        Assert.Equal(2, result.Data!.Criteria.Count);
        storage.Verify(s => s.UploadAsync(
            It.Is<string>(path => path.StartsWith("failing-rubrics/")),
            It.IsAny<Stream>(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            It.IsAny<CancellationToken>()), Times.Once);

        var second = await service.UploadAsync(Workbook(), null, uploader.Id);
        Assert.Equal(2, second.Data!.Version);
        Assert.False(db.FailingRubrics.Single(row => row.Version == 1).IsCurrent);
    }

    [Fact]
    public async Task Upload_RejectsNonExcelFiles()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var storage = new Mock<ISupabaseStorage>(MockBehavior.Strict);
        var service = new FailingRubricService(db, storage.Object, new FailingRubricExcelParser());

        var result = await service.UploadAsync(
            new FakeFile("criteria.pdf", "text"u8.ToArray()), null, Guid.NewGuid());

        Assert.Equal("INVALID_FILE_TYPE", result.ErrorCode);
        Assert.Empty(db.FailingRubrics);
    }

    [Fact]
    public async Task Upload_RejectsWorkbookWithoutTheHeaderAndCriteriaRows()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var uploader = AddStaff(db);
        await db.SaveChangesAsync();
        var service = new FailingRubricService(
            db, Mock.Of<ISupabaseStorage>(), new FailingRubricExcelParser());

        var noHeader = await service.UploadAsync(
            Workbook(["Title"], ["ID", "Area"]), null, uploader.Id);
        Assert.Equal("INVALID_EXCEL_FILE", noHeader.ErrorCode);

        var noRows = await service.UploadAsync(
            Workbook(["ID", "Area", "Failing condition", "Result"]), null, uploader.Id);
        Assert.Equal("INVALID_EXCEL_FILE", noRows.ErrorCode);

        var garbage = await service.UploadAsync(
            new FakeFile("criteria.xlsx", "not a workbook"u8.ToArray()), null, uploader.Id);
        Assert.Equal("INVALID_EXCEL_FILE", garbage.ErrorCode);

        Assert.Empty(db.FailingRubrics);
    }

    [Fact]
    public async Task Update_ReplacesTheFileAndItsCriteria_AndDeleteRemovesBoth()
    {
        var stored = new Dictionary<string, byte[]>();
        var storage = new Mock<ISupabaseStorage>();
        storage.Setup(s => s.UploadAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, Stream, string, CancellationToken>((path, content, _, _) =>
                stored[path] = ((MemoryStream)content).ToArray())
            .Returns(Task.CompletedTask);
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var uploader = AddStaff(db);
        await db.SaveChangesAsync();
        var service = new FailingRubricService(db, storage.Object, new FailingRubricExcelParser());

        var created = await service.UploadAsync(Workbook(), "v1", uploader.Id);
        var rubricId = created.Data!.FailingRubricId;
        Assert.Single(stored);

        var described = await service.UpdateAsync(rubricId, null, "v1 updated");
        Assert.True(described.IsSuccess, described.Error);
        Assert.Equal("v1 updated", described.Data!.FileDescription);
        Assert.Equal(2, described.Data.CriteriaCount);

        var replaced = await service.UpdateAsync(
            rubricId, WorkbookWithRow(["FC-03", "Q3 - Diagram", "No diagram.", "Fail Q3"]), "v2");
        Assert.True(replaced.IsSuccess, replaced.Error);
        Assert.Equal(2, replaced.Data!.Version);
        Assert.Equal("v2", replaced.Data.FileDescription);
        var row = Assert.Single(db.FailingCriteria.ToList());
        Assert.Equal("FC-03", row.Code);
        Assert.Equal(rubricId, row.FailingRubricId);
        Assert.Equal(2, stored.Count);
        storage.Verify(s => s.DeleteAsync(
            It.Is<string>(path => path != db.FailingRubrics.Single().FileUrl),
            It.IsAny<CancellationToken>()), Times.Once);

        var deleted = await service.DeleteAsync(rubricId);
        Assert.True(deleted.IsSuccess);
        Assert.Empty(db.FailingRubrics);
        Assert.Empty(db.FailingCriteria);
    }

    [Fact]
    public async Task Preview_ReturnsTheParsedCriteriaWithoutSaving()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var service = new FailingRubricService(
            db, Mock.Of<ISupabaseStorage>(), new FailingRubricExcelParser());

        var result = await service.PreviewAsync(Workbook());

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(2, result.Data!.CriteriaCount);
        Assert.Equal("FC-01", result.Data.Criteria[0].Code);
        Assert.Equal("Fail Q1", result.Data.Criteria[0].Consequence);
        Assert.Empty(db.FailingRubrics);
        Assert.Empty(db.FailingCriteria);
    }

    [Fact]
    public async Task Template_IsAValidWorkbookTheParserAccepts()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var service = new FailingRubricService(
            db, Mock.Of<ISupabaseStorage>(), new FailingRubricExcelParser());

        var content = service.GenerateTemplate();
        using var stream = new MemoryStream(content);
        var rows = new FailingRubricExcelParser().Read(stream);

        var row = Assert.Single(rows);
        Assert.Equal("FC-01", row.Code);
        Assert.Equal("Q1 - Cover page", row.Area);
    }

    [Fact]
    public async Task UpdateExamination_LinksTheRubricAndRejectsUnknownExamination()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var uploader = AddStaff(db);
        var examination = new Examination
        {
            Name = "Exam",
            StartDate = new DateOnly(2026, 1, 1),
            EndDate = new DateOnly(2026, 1, 2),
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow,
            SemesterId = Guid.NewGuid()
        };
        db.Examinations.Add(examination);
        await db.SaveChangesAsync();
        var service = new FailingRubricService(
            db, Mock.Of<ISupabaseStorage>(), new FailingRubricExcelParser());

        var created = await service.UploadAsync(Workbook(), null, uploader.Id);
        var rubricId = created.Data!.FailingRubricId;
        Assert.Null(created.Data.ExaminationId);

        var linked = await service.UpdateExaminationAsync(rubricId, examination.ExaminationId);
        Assert.True(linked.IsSuccess, linked.Error);
        Assert.Equal(examination.ExaminationId, linked.Data!.ExaminationId);
        Assert.Equal(examination.ExaminationId, db.FailingRubrics.Single().ExaminationId);

        var missing = await service.UpdateExaminationAsync(rubricId, Guid.NewGuid());
        Assert.Equal("EXAMINATION_NOT_FOUND", missing.ErrorCode);
    }

    [Fact]
    public async Task UpdateCriteria_ChangesTheRowAndReturnsAllCriteria_AndGetAllIncludesCriteria()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var uploader = AddStaff(db);
        await db.SaveChangesAsync();
        var service = new FailingRubricService(
            db, Mock.Of<ISupabaseStorage>(), new FailingRubricExcelParser());

        var created = await service.UploadAsync(Workbook(), null, uploader.Id);
        var rubricId = created.Data!.FailingRubricId;
        var criterionId = created.Data.Criteria[0].FailingCriteriaId;

        var updated = await service.UpdateCriteriaAsync(
            criterionId,
            new Application.DTOs.FailingRubrics.UpdateFailingCriteriaRequest
            {
                Code = "FC-01",
                Area = "Q1 - Cover page",
                FailingDescription = "Updated condition.",
                Consequence = "Fail whole paper"
            });
        Assert.True(updated.IsSuccess, updated.Error);
        Assert.Equal("Updated condition.", updated.Data!.Criteria[0].FailingDescription);
        Assert.Equal("Fail whole paper", updated.Data.Criteria[0].Consequence);
        Assert.Equal("Updated condition.", db.FailingCriteria.Single(row => row.FailingCriteriaId == criterionId).FailingDescription);

        var invalid = await service.UpdateCriteriaAsync(
            criterionId, new Application.DTOs.FailingRubrics.UpdateFailingCriteriaRequest());
        Assert.Equal("INVALID_FAILING_CRITERIA", invalid.ErrorCode);

        var missing = await service.UpdateCriteriaAsync(
            Guid.NewGuid(), new Application.DTOs.FailingRubrics.UpdateFailingCriteriaRequest
            {
                Code = "FC-01", Area = "Area", FailingDescription = "Desc", Consequence = "Fail"
            });
        Assert.Equal("FAILING_CRITERIA_NOT_FOUND", missing.ErrorCode);

        var all = await service.GetAllAsync(new Application.Common.PagedRequest { Page = 1, PageSize = 20 });
        var rubric = Assert.Single(all.Items);
        Assert.Equal(1, all.TotalCount);
        Assert.Equal(1, all.Page);
        Assert.Equal(20, all.PageSize);
        Assert.Equal(2, rubric.CriteriaCount);
        Assert.Equal(2, rubric.Criteria.Count);
        Assert.Contains(rubric.Criteria, item => item.FailingDescription == "Updated condition.");

        var page = await service.GetAllAsync(new Application.Common.PagedRequest { Page = 2, PageSize = 1 });
        Assert.Empty(page.Items);
        Assert.Equal(1, page.TotalCount);
        Assert.Equal(2, page.Page);
    }

    private static Staff AddStaff(TestDbContext db)
    {
        var staff = new Staff
        {
            Id = Guid.NewGuid(),
            FullName = "Examiner",
            StaffCode = "E1",
            Email = "e@test.local"
        };
        db.Staff.Add(staff);
        return staff;
    }

    private static FakeFile Workbook(params string[][] rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Criteria");
        for (var rowIndex = 0; rowIndex < rows.Length; rowIndex++)
            for (var column = 0; column < rows[rowIndex].Length; column++)
                sheet.Cell(rowIndex + 1, column + 1).Value = rows[rowIndex][column];
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return new FakeFile("criteria.xlsx", stream.ToArray());
    }

    private static FakeFile WorkbookWithRow(string[] row) =>
        Workbook(["ID", "Area", "Failing condition", "Result"], row);

    private static FakeFile Workbook()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Criteria");
        sheet.Cell(1, 1).Value = "QUESTION-LEVEL FAILING CRITERIA";
        sheet.Cell(2, 1).Value = "SWR302 SP26 PE1 - Template Compliance";
        sheet.Cell(3, 1).Value = "ID";
        sheet.Cell(3, 2).Value = "Area";
        sheet.Cell(3, 3).Value = "Failing condition";
        sheet.Cell(3, 4).Value = "Result";
        sheet.Cell(4, 1).Value = "FC-01";
        sheet.Cell(4, 2).Value = "Q1 - Cover page";
        sheet.Cell(4, 3).Value = "Missing project name.";
        sheet.Cell(4, 4).Value = "Fail Q1";
        sheet.Cell(5, 1).Value = "FC-02";
        sheet.Cell(5, 2).Value = "Q2 - Context diagram";
        sheet.Cell(5, 3).Value = "No context diagram.";
        sheet.Cell(5, 4).Value = "Fail Q2";
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return new FakeFile("criteria.xlsx", stream.ToArray());
    }

    private sealed record FakeFile(string FileName, byte[] Bytes) : IDocumentFile
    {
        public string? ContentType => null;
        public long Length => Bytes.Length;
        public Stream OpenReadStream() => new MemoryStream(Bytes);
        public Task CopyToAsync(Stream target, CancellationToken cancellationToken = default) =>
            target.WriteAsync(Bytes, cancellationToken).AsTask();
    }
}
