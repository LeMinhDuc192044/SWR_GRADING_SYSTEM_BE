using Application.Common;
using System.IO.Compression;
using Application.Common.Interfaces;
using Application.DTOs.Examinations;
using Application.Interfaces;
using Application.Services;
using Application.UnitTests.Helpers;
using Domain.Entities;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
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

        var semester = new Semester
        {
            SemesterId = Guid.NewGuid(),
            Status = SemesterStatus.Active,
            StartDate = VietnamTime.Today,
            EndDate = VietnamTime.Today.AddDays(60)
        };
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
            StartDate = VietnamTime.Today.AddDays(30),
            SemesterId = semester.SemesterId
        });
        Assert.Equal(current.GivenFileId, created.Data!.GivenFileId);
        Assert.Equal(2, created.Data.GivenFileVersion);

        var changed = await service.SetGivenFileAsync(saved!.ExaminationId, oldFile.GivenFileId);
        Assert.Equal(oldFile.GivenFileId, changed.Data!.GivenFileId);

        // A session held today locks the file even though the examination is still Draft and starts later.
        var session = new ExaminationSession
        {
            ExaminationId = saved.ExaminationId,
            ExaminationCode = "S1",
            StartDate = VietnamTime.Today,
            Status = ExaminationSessionStatus.CANCELLED
        };
        db.ExaminationSessions.Add(session);
        await db.SaveChangesAsync();
        Assert.True((await service.SetGivenFileAsync(saved.ExaminationId, current.GivenFileId)).IsSuccess);

        session.Status = default;
        await db.SaveChangesAsync();
        var tooLate = await service.SetGivenFileAsync(saved.ExaminationId, oldFile.GivenFileId);
        Assert.Equal("GIVEN_FILE_LOCKED", tooLate.ErrorCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<document/>")]
    [InlineData("<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">")]
    public async Task Upload_RejectsAPackageWithoutAValidWordDocument(string documentXml)
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var service = new GivenFileService(db, new Mock<ISupabaseStorage>(MockBehavior.Strict).Object);

        var result = await service.UploadAsync(Docx("a.docx", documentXml), null, Guid.NewGuid());

        Assert.Equal("INVALID_FILE_TYPE", result.ErrorCode);
    }

    [Fact]
    public async Task Upload_RetriesAndKeepsTheObject_WhenTheSaveCollides()
    {
        var interceptor = new FailOnce();
        var (db, manager) = await SeededContext(Guid.NewGuid().ToString(), interceptor);
        var storage = new Mock<ISupabaseStorage>();
        var service = new GivenFileService(db, storage.Object);

        var result = await service.UploadAsync(Docx("a.docx"), null, manager);

        Assert.True(result.IsSuccess, result.Error);
        Assert.True(interceptor.Failed);
        Assert.Single(await service.GetAllAsync());
        storage.Verify(s => s.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(true)]  // committed, only the acknowledgement was lost
    [InlineData(false)] // outcome unknown: the row is not visible yet
    public async Task Upload_KeepsTheStoredObject_WhenTheCommitFails(bool rowVisible)
    {
        var name = Guid.NewGuid().ToString();
        var (db, manager) = await SeededContext(name);
        var transaction = new Mock<IDbContextTransaction>();
        transaction.Setup(t => t.CommitAsync(It.IsAny<CancellationToken>())).Returns(async () =>
        {
            if (!rowVisible)
            {
                using var other = TestDbContextFactory.Create(name);
                other.GivenFiles.RemoveRange(other.GivenFiles);
                await other.SaveChangesAsync();
            }
            throw new IOException("connection lost");
        });
        db.Transaction = transaction.Object;
        var storage = new Mock<ISupabaseStorage>();
        var service = new GivenFileService(db, storage.Object);

        var upload = () => service.UploadAsync(Docx("a.docx"), null, manager);

        if (rowVisible)
            Assert.True((await upload()).IsSuccess);
        else
            await Assert.ThrowsAsync<IOException>(upload);
        storage.Verify(s => s.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SetGivenFile_ReportsAConflict_WhenTheExaminationStartsMeanwhile()
    {
        var name = Guid.NewGuid().ToString();
        using var db = TestDbContextFactory.Create(name);
        var file = new GivenFile { DisplayName = "v1", Version = 1, StoragePath = "a", IsCurrent = true };
        var examination = new Examination { Name = "PE", Status = ExaminationStatus.Draft, StartDate = VietnamTime.Today.AddDays(30) };
        db.GivenFiles.Add(file);
        db.Examinations.Add(examination);
        await db.SaveChangesAsync();

        using (var other = TestDbContextFactory.Create(name))
        {
            (await other.Examinations.FindAsync(examination.ExaminationId))!.Status = ExaminationStatus.Ongoing;
            await other.SaveChangesAsync();
        }

        var examinations = new Mock<IExaminationRepository>();
        examinations.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(examination);
        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns<CancellationToken>(ct => db.SaveChangesAsync(ct));
        var service = new ExaminationService(examinations.Object, Mock.Of<ISemesterRepository>(), Mock.Of<IPaperSetRepository>(), unitOfWork.Object, db);

        var result = await service.SetGivenFileAsync(examination.ExaminationId, file.GivenFileId);

        Assert.Equal("EXAMINATION_CONFLICT", result.ErrorCode);
    }

    [Fact]
    public async Task Upload_RejectsTheSameBytesAsTheCurrentVersion()
    {
        var (db, manager) = await SeededContext(Guid.NewGuid().ToString());
        var stored = new Dictionary<string, byte[]>();
        var storage = new Mock<ISupabaseStorage>();
        storage.Setup(s => s.UploadAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, Stream, string, CancellationToken>((path, content, _, _) =>
                stored[path] = ((MemoryStream)content).ToArray())
            .Returns(Task.CompletedTask);
        storage.Setup(s => s.DownloadAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string path, string name, CancellationToken _) =>
                new StoredFileDownload { Content = new MemoryStream(stored[path]), FileName = name, ContentType = "x" });
        var service = new GivenFileService(db, storage.Object);
        var file = Docx("a.docx");
        Assert.True((await service.UploadAsync(file, null, manager)).IsSuccess);

        var again = await service.UploadAsync(file, "another name", manager);

        Assert.Equal("GIVEN_FILE_ALREADY_CURRENT", again.ErrorCode);
        Assert.Single(stored);
    }

    [Fact]
    public async Task Upload_RejectsAFileThatBecameCurrentWhileItWasBeingStored()
    {
        var name = Guid.NewGuid().ToString();
        var (db, manager) = await SeededContext(name);
        var file = Docx("a.docx");
        var bytes = new MemoryStream();
        await file.CopyToAsync(bytes);
        var storage = new Mock<ISupabaseStorage>();
        storage.Setup(s => s.UploadAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                using var other = TestDbContextFactory.Create(name);
                other.GivenFiles.Add(new GivenFile { DisplayName = "b", Version = 1, StoragePath = "other", IsCurrent = true, UploadedById = manager });
                await other.SaveChangesAsync();
            });
        storage.Setup(s => s.DownloadAsync("other", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new StoredFileDownload { Content = new MemoryStream(bytes.ToArray()), FileName = "b", ContentType = "x" });
        var service = new GivenFileService(db, storage.Object);

        var result = await service.UploadAsync(file, null, manager);

        Assert.Equal("GIVEN_FILE_ALREADY_CURRENT", result.ErrorCode);
        Assert.Single(await service.GetAllAsync());
        storage.Verify(s => s.DeleteAsync(It.Is<string>(p => p != "other"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(false)] // another request assigns a given file
    [InlineData(true)]  // another request moves the exam day to today
    public async Task ExaminationWriters_DoNotUndoAConcurrentChange(bool dateMoved)
    {
        var name = Guid.NewGuid().ToString();
        using var db = TestDbContextFactory.Create(name);
        var file = new GivenFile { DisplayName = "v1", Version = 1, StoragePath = "a", IsCurrent = true };
        var examination = new Examination { Name = "PE", StartDate = VietnamTime.Today.AddDays(30) };
        db.GivenFiles.Add(file);
        db.Examinations.Add(examination);
        await db.SaveChangesAsync();

        using (var other = TestDbContextFactory.Create(name))
        {
            var theirs = (await other.Examinations.FindAsync(examination.ExaminationId))!;
            if (dateMoved) theirs.StartDate = VietnamTime.Today;
            else theirs.GivenFileId = file.GivenFileId;
            await other.SaveChangesAsync();
        }

        var examinations = new Mock<IExaminationRepository>();
        examinations.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(examination);
        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns<CancellationToken>(ct => db.SaveChangesAsync(ct));
        var paperSets = new Mock<IPaperSetRepository>();
        paperSets.Setup(r => r.FindAsync(It.IsAny<System.Linq.Expressions.Expression<Func<PaperSet, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        paperSets.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaperSet { Status = PaperSetStatus.Ready });
        var service = new ExaminationService(examinations.Object, Mock.Of<ISemesterRepository>(), paperSets.Object, unitOfWork.Object, db);

        if (dateMoved)
        {
            var result = await service.SetGivenFileAsync(examination.ExaminationId, file.GivenFileId);
            Assert.Equal("EXAMINATION_CONFLICT", result.ErrorCode);
        }
        else
        {
            examinations.Verify(r => r.Update(It.IsAny<Examination>()), Times.Never);
            var result = await service.AddPaperSetsAsync(examination.ExaminationId,
                new AddPaperSetsToExaminationRequest { PaperSetIds = [Guid.NewGuid()] });
            examinations.Verify(r => r.Update(It.IsAny<Examination>()), Times.Never);
            using var check = TestDbContextFactory.Create(name);
            Assert.Equal(file.GivenFileId, (await check.Examinations.FindAsync(examination.ExaminationId))!.GivenFileId);
        }
    }

    private static async Task<(TestDbContext Db, Guid ManagerId)> SeededContext(string name, params IInterceptor[] interceptors)
    {
        var options = new DbContextOptionsBuilder<TestDbContext>()
            .UseInMemoryDatabase(name)
            .AddInterceptors(interceptors)
            .Options;
        var db = new TestDbContext(options);
        var manager = new Staff { Id = Guid.NewGuid(), FullName = "Manager", StaffCode = "M1", Email = "m@test.local" };
        db.Staff.Add(manager);
        await db.SaveChangesAsync();
        return (db, manager.Id);
    }

    private sealed class FailOnce : SaveChangesInterceptor
    {
        public bool Failed { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!Failed && eventData.Context!.ChangeTracker.Entries<GivenFile>().Any(e => e.State == EntityState.Added))
            {
                Failed = true;
                throw new DbUpdateException("version taken");
            }
            return new(result);
        }
    }

    private static void Write(ZipArchive zip, string path, string content)
    {
        using var writer = new StreamWriter(zip.CreateEntry(path).Open());
        writer.Write(content);
    }

    [Fact]
    public async Task Upload_RejectsAPackageWithoutItsRelationships()
    {
        using var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());
        var service = new GivenFileService(db, new Mock<ISupabaseStorage>(MockBehavior.Strict).Object);

        var result = await service.UploadAsync(Docx("a.docx", withRelationships: false), null, Guid.NewGuid());

        Assert.Equal("INVALID_FILE_TYPE", result.ErrorCode);
    }

    private static FakeFile Docx(
        string name,
        string documentXml = "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"/>",
        bool withRelationships = true)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(zip, "[Content_Types].xml",
                "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
            if (withRelationships)
                Write(zip, "_rels/.rels",
                    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
            Write(zip, "word/document.xml", documentXml);
        }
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
