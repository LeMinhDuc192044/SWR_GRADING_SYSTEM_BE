using Application.Common.Interfaces;
using Application.Interfaces;
using Application.Services;
using Application.UnitTests.Helpers;
using Domain.Entities;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace Application.UnitTests;

public class SemesterPurgeTests
{
    [Fact]
    public async Task PurgeAsync_DeletesSemesterPaperSetsAndEverythingCreatedUnderIt()
    {
        var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());

        var semester = new Semester
        {
            SemesterId = Guid.NewGuid(),
            SemesterCode = "FA24",
            Name = "Fall 2024",
            StartDate = new DateOnly(2024, 9, 1),
            EndDate = new DateOnly(2024, 12, 31),
            Status = SemesterStatus.Active,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var otherSemester = new Semester
        {
            SemesterId = Guid.NewGuid(),
            SemesterCode = "SP25",
            Name = "Spring 2025",
            StartDate = new DateOnly(2025, 1, 1),
            EndDate = new DateOnly(2025, 4, 30),
            Status = SemesterStatus.Active,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var examination = new Examination
        {
            ExaminationId = Guid.NewGuid(),
            SemesterId = semester.SemesterId,
            Name = "SWR Final",
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var otherExamination = new Examination
        {
            ExaminationId = Guid.NewGuid(),
            SemesterId = otherSemester.SemesterId,
            Name = "Other examination",
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var paperSet = new PaperSet
        {
            PaperSetId = Guid.NewGuid(),
            PaperSetCode = "PS1",
            ExaminationId = examination.ExaminationId,
            FileQuestionDocs = "paper-sets/PS1/EQ/questions.docx",
            TotalQuestions = 1,
            UploadedById = Guid.NewGuid(),
            CreatedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow
        };

        var question = new Question
        {
            QuestionId = Guid.NewGuid(),
            PaperSetId = paperSet.PaperSetId,
            Title = "Q1",
            Content = "Draw the diagram",
            Point = 1,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var session = new ExaminationSession
        {
            ExaminationSessionId = Guid.NewGuid(),
            SemesterId = semester.SemesterId,
            ExaminationId = examination.ExaminationId,
            PaperSetId = paperSet.PaperSetId,
            ExaminationCode = "SWR-01",
            StartDate = new DateOnly(2024, 10, 1),
            StartTime = new TimeOnly(8, 0),
            Status = ExaminationSessionStatus.STARTED,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var otherSession = new ExaminationSession
        {
            ExaminationSessionId = Guid.NewGuid(),
            SemesterId = otherSemester.SemesterId,
            ExaminationId = otherExamination.ExaminationId,
            ExaminationCode = "OTHER-01",
            StartDate = new DateOnly(2025, 3, 1),
            StartTime = new TimeOnly(8, 0),
            Status = ExaminationSessionStatus.STARTED,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var student = new Student
        {
            Id = Guid.NewGuid(),
            StudentCode = "SE180001",
            FullName = "Nguyen Van A",
            Email = "se180001@fpt.edu.vn",
            Major = "SE",
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var submission = new StudentSubmission
        {
            SubmissionId = Guid.NewGuid(),
            FileSubmissions = "submissions/s1/answer.zip",
            StudentId = student.Id,
            ExaminationSessionId = session.ExaminationSessionId,
            UploadedById = Guid.NewGuid(),
            Status = SubmissionStatus.Final,
            CreatedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow
        };

        var parsedAnswer = new SubmissionParsedAnswer
        {
            ParsedAnswerId = Guid.NewGuid(),
            SubmissionId = submission.SubmissionId,
            QuestionId = question.QuestionId,
            ExtractedImageUrl = "submissions/s1/images/diagram.png",
            CreatedAt = DateTime.UtcNow
        };

        var history = new SubmissionGradingHistory
        {
            HistoryId = Guid.NewGuid(),
            SubmissionId = submission.SubmissionId,
            EvaluationType = EvaluationType.Lecturer,
            GradingRound = 1,
            TotalScore = 8,
            CreatedAt = DateTime.UtcNow
        };

        var detail = new SubmissionItemDetail
        {
            DetailId = Guid.NewGuid(),
            EvaluationId = history.HistoryId,
            ParsedAnswerId = parsedAnswer.ParsedAnswerId,
            Score = 1,
            Comment = "ok"
        };

        var gradingSession = new GradingSession
        {
            GradingSessionId = Guid.NewGuid(),
            ExaminationSessionId = session.ExaminationSessionId,
            Title = "SWR grading",
            CreatedDate = new DateOnly(2024, 10, 2),
            UpdatedDate = new DateOnly(2024, 10, 2)
        };

        var paperSetGradingSession = new GradingSession
        {
            GradingSessionId = Guid.NewGuid(),
            ExaminationSessionId = otherSession.ExaminationSessionId,
            Title = "Paper-set-linked grading",
            CreatedDate = new DateOnly(2025, 3, 2),
            UpdatedDate = new DateOnly(2025, 3, 2)
        };
        paperSet.GradingSessions.Add(paperSetGradingSession);

        var assignment = new Assignment
        {
            AssignmentId = Guid.NewGuid(),
            StaffId = Guid.NewGuid(),
            GradingSessionId = gradingSession.GradingSessionId,
            SubmissionId = submission.SubmissionId,
            AssignedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow
        };

        var application = new Domain.Entities.Application
        {
            Id = Guid.NewGuid(),
            StudentId = student.Id,
            SubmissionId = submission.SubmissionId,
            reason = "Please regrade",
            Status = ApplicationStatus.PENDING,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        db.Semesters.AddRange(semester, otherSemester);
        db.Examinations.AddRange(examination, otherExamination);
        db.PaperSets.Add(paperSet);
        db.Questions.Add(question);
        db.ExaminationSessions.AddRange(session, otherSession);
        db.Students.Add(student);
        db.StudentSubmissions.Add(submission);
        db.SubmissionParsedAnswers.Add(parsedAnswer);
        db.SubmissionGradingHistories.Add(history);
        db.SubmissionItemDetails.Add(detail);
        db.GradingSessions.AddRange(gradingSession, paperSetGradingSession);
        db.Assignments.Add(assignment);
        db.Applications.Add(application);
        db.StudentSemesters.Add(new StudentSemester
        {
            StudentId = student.Id,
            SemesterId = semester.SemesterId,
            StaffId = Guid.NewGuid()
        });
        db.StudentExaminationSessions.Add(new StudentExaminationSession
        {
            StudentId = student.Id,
            ExaminationSessionId = session.ExaminationSessionId
        });
        await db.SaveChangesAsync();

        var semesterRepository = new Mock<ISemesterRepository>();
        semesterRepository
            .Setup(repository => repository.GetByIdAsync(semester.SemesterId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(semester);

        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork
            .Setup(work => work.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken token) => db.SaveChangesAsync(token));

        var storage = new Mock<ISupabaseStorage>();
        storage
            .Setup(s => s.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var service = new SemesterService(
            semesterRepository.Object,
            new Mock<IExaminationRepository>().Object,
            new Mock<IPaperSetRepository>().Object,
            new Mock<IUserRepository>().Object,
            db,
            unitOfWork.Object,
            storage.Object);

        var result = await service.PurgeAsync(semester.SemesterId);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Data!.Examinations);
        Assert.Equal(1, result.Data.ExaminationSessions);
        Assert.Equal(1, result.Data.PaperSetsDeleted);
        Assert.Equal(2, result.Data.GradingSessions);
        Assert.Equal(1, result.Data.Assignments);
        Assert.Equal(1, result.Data.Submissions);
        Assert.Equal(1, result.Data.ParsedAnswers);
        Assert.Equal(1, result.Data.GradingHistories);
        Assert.Equal(1, result.Data.Applications);
        Assert.Equal(1, result.Data.StudentSemesters);
        Assert.Equal(3, result.Data.StoredFilesDeleted);
        Assert.Equal(0, result.Data.StoredFilesFailed);

        // The semester and everything created under it are gone, including its paper sets.
        Assert.Single(await db.Semesters.ToListAsync());
        Assert.Single(await db.Examinations.ToListAsync());
        Assert.Single(await db.ExaminationSessions.ToListAsync());
        Assert.NotNull(await db.Semesters.FindAsync(otherSemester.SemesterId));
        Assert.NotNull(await db.Examinations.FindAsync(otherExamination.ExaminationId));
        Assert.NotNull(await db.ExaminationSessions.FindAsync(otherSession.ExaminationSessionId));
        Assert.Empty(await db.PaperSets.ToListAsync());
        Assert.Empty(await db.Questions.ToListAsync());
        Assert.Empty(await db.GradingSessions.ToListAsync());
        Assert.Empty(await db.Assignments.ToListAsync());
        Assert.Empty(await db.StudentSubmissions.ToListAsync());
        Assert.Empty(await db.SubmissionParsedAnswers.ToListAsync());
        Assert.Empty(await db.SubmissionGradingHistories.ToListAsync());
        Assert.Empty(await db.SubmissionItemDetails.ToListAsync());
        Assert.Empty(await db.Applications.ToListAsync());
        Assert.Empty(await db.StudentSemesters.ToListAsync());
        Assert.Empty(await db.StudentExaminationSessions.ToListAsync());

        // The paper set files are removed with the paper set.
        storage.Verify(s => s.DeleteAsync("paper-sets/PS1/EQ/questions.docx", It.IsAny<CancellationToken>()), Times.Once);
        storage.Verify(s => s.DeleteAsync("submissions/s1/answer.zip", It.IsAny<CancellationToken>()), Times.Once);
        storage.Verify(s => s.DeleteAsync("submissions/s1/images/diagram.png", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task PurgeAsync_DeletesPaperSetUsedOnlyByAnExaminationSession()
    {
        var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());

        var semester = new Semester
        {
            SemesterId = Guid.NewGuid(),
            SemesterCode = "SU24",
            Name = "Summer 2024",
            StartDate = new DateOnly(2024, 6, 1),
            EndDate = new DateOnly(2024, 8, 31),
            Status = SemesterStatus.Active,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var examination = new Examination
        {
            ExaminationId = Guid.NewGuid(),
            SemesterId = semester.SemesterId,
            Name = "SWR Midterm",
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        // Not linked to the examination, only to the session that uses it.
        var paperSet = new PaperSet
        {
            PaperSetId = Guid.NewGuid(),
            PaperSetCode = "PS2",
            ExaminationId = null,
            Status = PaperSetStatus.Used,
            FileQuestionDocs = "paper-sets/PS2/EQ/questions.docx",
            TotalQuestions = 1,
            UploadedById = Guid.NewGuid(),
            CreatedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow
        };

        var session = new ExaminationSession
        {
            ExaminationSessionId = Guid.NewGuid(),
            SemesterId = semester.SemesterId,
            ExaminationId = examination.ExaminationId,
            PaperSetId = paperSet.PaperSetId,
            ExaminationCode = "SWR-02",
            StartDate = new DateOnly(2024, 7, 1),
            StartTime = new TimeOnly(8, 0),
            Status = ExaminationSessionStatus.STARTED,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        db.Semesters.Add(semester);
        db.Examinations.Add(examination);
        db.PaperSets.Add(paperSet);
        db.ExaminationSessions.Add(session);
        await db.SaveChangesAsync();

        var semesterRepository = new Mock<ISemesterRepository>();
        semesterRepository
            .Setup(repository => repository.GetByIdAsync(semester.SemesterId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(semester);

        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork
            .Setup(work => work.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken token) => db.SaveChangesAsync(token));

        var storage = new Mock<ISupabaseStorage>();
        storage
            .Setup(s => s.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var service = new SemesterService(
            semesterRepository.Object,
            new Mock<IExaminationRepository>().Object,
            new Mock<IPaperSetRepository>().Object,
            new Mock<IUserRepository>().Object,
            db,
            unitOfWork.Object,
            storage.Object);

        var result = await service.PurgeAsync(semester.SemesterId);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Data!.PaperSetsDeleted);
        Assert.Empty(await db.Semesters.ToListAsync());
        Assert.Empty(await db.ExaminationSessions.ToListAsync());
        Assert.Empty(await db.PaperSets.ToListAsync());

        storage.Verify(s => s.DeleteAsync("paper-sets/PS2/EQ/questions.docx", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task PurgeAsync_DetachesAnswersAndElementsThatOnlyReferenceTheDeletedDiagram()
    {
        var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());

        var semester = new Semester
        {
            SemesterId = Guid.NewGuid(),
            SemesterCode = "SP30",
            Name = "Spring 2030",
            StartDate = new DateOnly(2030, 1, 1),
            EndDate = new DateOnly(2030, 4, 30),
            Status = SemesterStatus.Active,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var examination = new Examination
        {
            ExaminationId = Guid.NewGuid(),
            SemesterId = semester.SemesterId,
            Name = "SWR Final",
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var paperSet = new PaperSet
        {
            PaperSetId = Guid.NewGuid(),
            PaperSetCode = "PS30",
            ExaminationId = examination.ExaminationId,
            TotalQuestions = 1,
            UploadedById = Guid.NewGuid(),
            CreatedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow
        };

        var diagram = new Diagram { DiagramId = Guid.NewGuid(), Name = "Use case diagram" };
        var element = new DiagramElement
        {
            ElementId = Guid.NewGuid(),
            DiagramId = diagram.DiagramId,
            ElementCode = "UC01",
            Name = "Login"
        };

        var question = new Question
        {
            QuestionId = Guid.NewGuid(),
            PaperSetId = paperSet.PaperSetId,
            DiagramId = diagram.DiagramId,
            Title = "Q1",
            Content = "Draw the use case diagram",
            Point = 1,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var session = new ExaminationSession
        {
            ExaminationSessionId = Guid.NewGuid(),
            SemesterId = semester.SemesterId,
            ExaminationId = examination.ExaminationId,
            PaperSetId = paperSet.PaperSetId,
            ExaminationCode = "SWR-30",
            StartDate = new DateOnly(2030, 3, 1),
            StartTime = new TimeOnly(8, 0),
            Status = ExaminationSessionStatus.STARTED,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        // A different semester keeps its own paper set, but one of its answers and one of its
        // elements still point at the diagram element deleted by the purge.
        var otherSemester = new Semester
        {
            SemesterId = Guid.NewGuid(),
            SemesterCode = "SP31",
            Name = "Spring 2031",
            StartDate = new DateOnly(2031, 1, 1),
            EndDate = new DateOnly(2031, 4, 30),
            Status = SemesterStatus.Active,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var otherPaperSet = new PaperSet
        {
            PaperSetId = Guid.NewGuid(),
            PaperSetCode = "PS31",
            TotalQuestions = 1,
            UploadedById = Guid.NewGuid(),
            CreatedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow
        };

        var otherDiagram = new Diagram { DiagramId = Guid.NewGuid(), Name = "Use case diagram" };

        // The other paper set reuses the purged diagram, so only the link has to be cleared.
        var otherQuestion = new Question
        {
            QuestionId = Guid.NewGuid(),
            PaperSetId = otherPaperSet.PaperSetId,
            DiagramId = diagram.DiagramId,
            Title = "Q1",
            Content = "Draw the use case diagram",
            Point = 1,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var otherSubmission = new StudentSubmission
        {
            SubmissionId = Guid.NewGuid(),
            StudentId = Guid.NewGuid(),
            UploadedById = Guid.NewGuid(),
            Status = SubmissionStatus.Final,
            CreatedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow
        };

        var otherAnswer = new SubmissionParsedAnswer
        {
            ParsedAnswerId = Guid.NewGuid(),
            SubmissionId = otherSubmission.SubmissionId,
            QuestionId = otherQuestion.QuestionId,
            ElementId = element.ElementId,
            CreatedAt = DateTime.UtcNow
        };

        var otherElement = new DiagramElement
        {
            ElementId = Guid.NewGuid(),
            DiagramId = otherDiagram.DiagramId,
            ElementCode = "UC01",
            Name = "Login copy",
            ElementReferenceId = element.ElementId
        };

        db.AddRange(semester, examination, paperSet, diagram, element, question, session);
        db.AddRange(otherSemester, otherPaperSet, otherDiagram, otherQuestion, otherSubmission, otherAnswer, otherElement);
        await db.SaveChangesAsync();

        var semesterRepository = new Mock<ISemesterRepository>();
        semesterRepository
            .Setup(repository => repository.GetByIdAsync(semester.SemesterId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(semester);

        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork
            .Setup(work => work.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken token) => db.SaveChangesAsync(token));

        var service = new SemesterService(
            semesterRepository.Object,
            new Mock<IExaminationRepository>().Object,
            new Mock<IPaperSetRepository>().Object,
            new Mock<IUserRepository>().Object,
            db,
            unitOfWork.Object,
            new Mock<ISupabaseStorage>().Object);

        var result = await service.PurgeAsync(semester.SemesterId);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Data!.ParsedAnswers);

        // The purged semester and its diagram are gone.
        Assert.Null(await db.Semesters.FindAsync(semester.SemesterId));
        Assert.Null(await db.PaperSets.FindAsync(paperSet.PaperSetId));
        Assert.Null(await db.Questions.FindAsync(question.QuestionId));
        Assert.Null(await db.Diagrams.FindAsync(diagram.DiagramId));
        Assert.Null(await db.DiagramElements.FindAsync(element.ElementId));

        // The other semester keeps its answer and element, detached from the deleted rows.
        var storedAnswer = await db.SubmissionParsedAnswers.FindAsync(otherAnswer.ParsedAnswerId);
        Assert.NotNull(storedAnswer);
        Assert.Null(storedAnswer!.ElementId);

        var storedElement = await db.DiagramElements.FindAsync(otherElement.ElementId);
        Assert.NotNull(storedElement);
        Assert.Null(storedElement!.ElementReferenceId);

        var storedQuestion = await db.Questions.FindAsync(otherQuestion.QuestionId);
        Assert.NotNull(storedQuestion);
        Assert.Null(storedQuestion!.DiagramId);
    }

    [Fact]
    public async Task PurgeAsync_DeletesSubmissionGradingHistoryAndAssignmentLinkedThroughPaperSetOnly()
    {
        var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());

        var semester = new Semester
        {
            SemesterId = Guid.NewGuid(),
            SemesterCode = "FA29",
            Name = "Fall 2029",
            StartDate = new DateOnly(2029, 9, 1),
            EndDate = new DateOnly(2029, 12, 31),
            Status = SemesterStatus.Active,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var examination = new Examination
        {
            ExaminationId = Guid.NewGuid(),
            SemesterId = semester.SemesterId,
            Name = "SWR Final",
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var paperSet = new PaperSet
        {
            PaperSetId = Guid.NewGuid(),
            PaperSetCode = "PS29",
            ExaminationId = examination.ExaminationId,
            TotalQuestions = 1,
            UploadedById = Guid.NewGuid(),
            CreatedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow
        };

        var question = new Question
        {
            QuestionId = Guid.NewGuid(),
            PaperSetId = paperSet.PaperSetId,
            Title = "Q1",
            Content = "Draw the diagram",
            Point = 1,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        // The submission was uploaded without an examination session, so only its parsed answer
        // ties it to the paper set of the purged semester.
        var student = new Student
        {
            Id = Guid.NewGuid(),
            StudentCode = "SE180029",
            FullName = "Nguyen Van B",
            Email = "se180029@fpt.edu.vn",
            Major = "SE",
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var submission = new StudentSubmission
        {
            SubmissionId = Guid.NewGuid(),
            FileSubmissions = "submissions/s29/answer.zip",
            StudentId = student.Id,
            ExaminationSessionId = null,
            UploadedById = Guid.NewGuid(),
            Status = SubmissionStatus.Final,
            CreatedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow
        };

        var parsedAnswer = new SubmissionParsedAnswer
        {
            ParsedAnswerId = Guid.NewGuid(),
            SubmissionId = submission.SubmissionId,
            QuestionId = question.QuestionId,
            CreatedAt = DateTime.UtcNow
        };

        var history = new SubmissionGradingHistory
        {
            HistoryId = Guid.NewGuid(),
            SubmissionId = submission.SubmissionId,
            EvaluationType = EvaluationType.Lecturer,
            GradingRound = 1,
            TotalScore = 9,
            Status = SubmissionGradingHistoryStatus.OFFICIAL,
            CreatedAt = DateTime.UtcNow
        };

        var detail = new SubmissionItemDetail
        {
            DetailId = Guid.NewGuid(),
            EvaluationId = history.HistoryId,
            ParsedAnswerId = parsedAnswer.ParsedAnswerId,
            Score = 1,
            Comment = "ok"
        };

        // The assignment sits in a grading session of another semester, so only its submission
        // links it to the purged semester.
        var otherSemester = new Semester
        {
            SemesterId = Guid.NewGuid(),
            SemesterCode = "SP30",
            Name = "Spring 2030",
            StartDate = new DateOnly(2030, 1, 1),
            EndDate = new DateOnly(2030, 4, 30),
            Status = SemesterStatus.Active,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var otherExamination = new Examination
        {
            ExaminationId = Guid.NewGuid(),
            SemesterId = otherSemester.SemesterId,
            Name = "Other examination",
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var otherSession = new ExaminationSession
        {
            ExaminationSessionId = Guid.NewGuid(),
            SemesterId = otherSemester.SemesterId,
            ExaminationId = otherExamination.ExaminationId,
            ExaminationCode = "OTHER-30",
            StartDate = new DateOnly(2030, 3, 1),
            StartTime = new TimeOnly(8, 0),
            Status = ExaminationSessionStatus.STARTED,
            CreatedDay = DateTime.UtcNow,
            UpdatedDay = DateTime.UtcNow
        };

        var otherGradingSession = new GradingSession
        {
            GradingSessionId = Guid.NewGuid(),
            ExaminationSessionId = otherSession.ExaminationSessionId,
            Title = "Other grading",
            CreatedDate = new DateOnly(2030, 3, 2),
            UpdatedDate = new DateOnly(2030, 3, 2)
        };

        var assignment = new Assignment
        {
            AssignmentId = Guid.NewGuid(),
            StaffId = Guid.NewGuid(),
            GradingSessionId = otherGradingSession.GradingSessionId,
            SubmissionId = submission.SubmissionId,
            AssignedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow
        };

        db.AddRange(semester, examination, paperSet, question, student, submission, parsedAnswer, history, detail);
        db.AddRange(otherSemester, otherExamination, otherSession, otherGradingSession, assignment);
        await db.SaveChangesAsync();

        var semesterRepository = new Mock<ISemesterRepository>();
        semesterRepository
            .Setup(repository => repository.GetByIdAsync(semester.SemesterId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(semester);

        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork
            .Setup(work => work.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken token) => db.SaveChangesAsync(token));

        var storage = new Mock<ISupabaseStorage>();
        storage
            .Setup(s => s.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var service = new SemesterService(
            semesterRepository.Object,
            new Mock<IExaminationRepository>().Object,
            new Mock<IPaperSetRepository>().Object,
            new Mock<IUserRepository>().Object,
            db,
            unitOfWork.Object,
            storage.Object);

        var result = await service.PurgeAsync(semester.SemesterId);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Data!.Submissions);
        Assert.Equal(1, result.Data.GradingHistories);
        Assert.Equal(1, result.Data.Assignments);

        // Nothing of the purged semester is kept as disabled or archived.
        Assert.Empty(await db.StudentSubmissions.ToListAsync());
        Assert.Empty(await db.SubmissionParsedAnswers.ToListAsync());
        Assert.Empty(await db.SubmissionGradingHistories.ToListAsync());
        Assert.Empty(await db.SubmissionItemDetails.ToListAsync());
        Assert.Empty(await db.Assignments.ToListAsync());
        Assert.Empty(await db.PaperSets.ToListAsync());
        Assert.Empty(await db.Questions.ToListAsync());

        // The other semester keeps its session and grading session.
        Assert.NotNull(await db.ExaminationSessions.FindAsync(otherSession.ExaminationSessionId));
        Assert.NotNull(await db.GradingSessions.FindAsync(otherGradingSession.GradingSessionId));

        storage.Verify(s => s.DeleteAsync("submissions/s29/answer.zip", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task PurgeAsync_ReturnsNotFoundForUnknownSemester()
    {
        var db = TestDbContextFactory.Create(Guid.NewGuid().ToString());

        var semesterRepository = new Mock<ISemesterRepository>();
        semesterRepository
            .Setup(repository => repository.GetByIdAsync(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Semester?)null);

        var service = new SemesterService(
            semesterRepository.Object,
            new Mock<IExaminationRepository>().Object,
            new Mock<IPaperSetRepository>().Object,
            new Mock<IUserRepository>().Object,
            db,
            new Mock<IUnitOfWork>().Object,
            new Mock<ISupabaseStorage>().Object);

        var result = await service.PurgeAsync(Guid.NewGuid());

        Assert.False(result.IsSuccess);
        Assert.Equal("SEMESTER_NOT_FOUND", result.ErrorCode);
        Assert.Empty(await db.Semesters.ToListAsync());
    }
}
