using System.IO.Compression;
using Application.Common.Interfaces;
using Application.DTOs.Examinations;
using Application.Interfaces;
using Application.Services;
using Application.UnitTests.Helpers;
using Domain.Entities;
using Domain.Enums;
using Moq;

namespace Application.UnitTests;

public class GivenFileServiceTests
{
    [Fact]
    public async Task Upload_VersionsFiles_AndKeepsOnlyTheNewestCurrent()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var manager = new Staff { Id = Guid.NewGuid(), FullName = "Manager", StaffCode = "M1", Email = "m@test.local" };
        db.Staff.Add(manager);
        await db.SaveChangesAsync();
        var service = new GivenFileService(db, Mock.Of<ISupabaseStorage>());

        var first = await service.UploadAsync(Docx("Template.docx"), null, manager.Id);
        var second = await service.UploadAsync(Docx("Template.docx"), "Template FA26", manager.Id);
        var all = await service.GetAllAsync();

        Assert.True(first.IsSuccess, first.Error);
        Assert.Equal(2, second.Data!.Version);
        Assert.Equal(second.Data.GivenFileId, Assert.Single(all, f => f.IsCurrent).GivenFileId);

        await service.SetCurrentAsync(first.Data!.GivenFileId);
        Assert.Equal(1, Assert.Single(await service.GetAllAsync(), f => f.IsCurrent).Version);
    }

    [Theory]
    [InlineData("notes.pdf")]
    [InlineData("renamed.docx")]
    public async Task Upload_RejectsAnythingThatIsNotADocx(string fileName)
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var storage = new Mock<ISupabaseStorage>(MockBehavior.Strict);
        var service = new GivenFileService(db, storage.Object);

        var result = await service.UploadAsync(new FakeFile(fileName, "plain text"u8.ToArray()), null, Guid.NewGuid());

        Assert.Equal("INVALID_FILE_TYPE", result.ErrorCode);
    }

    [Fact]
    public async Task Examination_TakesTheCurrentFile_AndItOnlyChangesWhileDraft()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var oldFile = new GivenFile { DisplayName = "v1", Version = 1, StoragePath = "a" };
        var current = new GivenFile { DisplayName = "v2", Version = 2, StoragePath = "b", IsCurrent = true };
        db.GivenFiles.AddRange(oldFile, current);
        await db.SaveChangesAsync();

        var semester = new Semester { SemesterId = Guid.NewGuid(), Status = SemesterStatus.Active };
        var semesters = new Mock<ISemesterRepository>();
        semesters.Setup(r => r.GetByIdAsync(semester.SemesterId, It.IsAny<CancellationToken>())).ReturnsAsync(semester);
        var examinations = new Mock<IExaminationRepository>();
        Examination? saved = null;
        examinations.Setup(r => r.AddAsync(It.IsAny<Examination>(), It.IsAny<CancellationToken>()))
            .Callback<Examination, CancellationToken>((e, _) => saved = e);
        examinations.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => saved);
        var paperSets = new Mock<IPaperSetRepository>();
        paperSets.Setup(r => r.FindAsync(It.IsAny<System.Linq.Expressions.Expression<Func<PaperSet, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var service = new ExaminationService(examinations.Object, semesters.Object, paperSets.Object, Mock.Of<IUnitOfWork>(), db);

        var created = await service.CreateAsync(new CreateExaminationRequest
        {
            Name = "PE",
            ExaminationType = ExaminationType.PE,
            StartDate = new DateOnly(2026, 12, 20),
            SemesterId = semester.SemesterId
        });
        Assert.Equal(current.GivenFileId, created.Data!.GivenFileId);
        Assert.Equal(2, created.Data.GivenFileVersion);

        var changed = await service.SetGivenFileAsync(saved!.ExaminationId, oldFile.GivenFileId);
        Assert.Equal(oldFile.GivenFileId, changed.Data!.GivenFileId);

        saved.Status = ExaminationStatus.Ongoing;
        var tooLate = await service.SetGivenFileAsync(saved.ExaminationId, current.GivenFileId);
        Assert.Equal("EXAMINATION_NOT_DRAFT", tooLate.ErrorCode);
    }

    private static FakeFile Docx(string name)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            zip.CreateEntry("word/document.xml");
        return new FakeFile(name, stream.ToArray());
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
