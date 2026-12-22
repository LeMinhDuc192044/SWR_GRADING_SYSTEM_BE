using Application.Common.Interfaces;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Application.UnitTests.Helpers;

public class TestDbContext : DbContext, IApplicationDbContext
{
    public TestDbContext(DbContextOptions<TestDbContext> options) : base(options) { }

    public DbSet<User> Users => Set<User>();
    public DbSet<Student> Students => Set<Student>();
    public DbSet<Staff> Staff => Set<Staff>();
    public DbSet<PaperSet> PaperSets => Set<PaperSet>();
    public DbSet<Examination> Examinations => Set<Examination>();
    public DbSet<GivenFile> GivenFiles => Set<GivenFile>();
    public DbSet<FailingRubric> FailingRubrics => Set<FailingRubric>();
    public DbSet<FailingCriteria> FailingCriteria => Set<FailingCriteria>();
    public DbSet<StudentSubmission> StudentSubmissions => Set<StudentSubmission>();
    public DbSet<StudentSubmission> Submissions => StudentSubmissions;
    public DbSet<StudentExaminationSession> StudentExaminationSessions => Set<StudentExaminationSession>();
    public DbSet<ExaminationSession> ExaminationSessions => Set<ExaminationSession>();
    public DbSet<Semester> Semesters => Set<Semester>();
    public DbSet<StudentSemester> StudentSemesters => Set<StudentSemester>();
    // public DbSet<GradingDiary> GradingDiaries => Set<GradingDiary>();
    public DbSet<Diagram> Diagrams => Set<Diagram>();
    public DbSet<Question> Questions => Set<Question>();
    public DbSet<QuestionCriteria> QuestionCriteria => Set<QuestionCriteria>();
    public DbSet<DiagramElement> DiagramElements => Set<DiagramElement>();
    public DbSet<SubmissionParsedAnswer> SubmissionParsedAnswers => Set<SubmissionParsedAnswer>();
    public DbSet<SubmissionGradingHistory> SubmissionGradingHistories => Set<SubmissionGradingHistory>();
    public DbSet<SubmissionItemDetail> SubmissionItemDetails => Set<SubmissionItemDetail>();
    public DbSet<GradingSession> GradingSessions => Set<GradingSession>();
    public DbSet<GradingSessionStudentSubmission> GradingSessionStudentSubmissions => Set<GradingSessionStudentSubmission>();
    public DbSet<Assignment> Assignments => Set<Assignment>();
    public DbSet<Domain.Entities.Application> Applications => Set<Domain.Entities.Application>();
    public DbSet<AiModel> AiModels => Set<AiModel>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.Entity<StudentSemester>()
            .HasKey(ss => new { ss.StudentId, ss.SemesterId });

        builder.Entity<StudentExaminationSession>()
            .HasKey(ses => new { ses.StudentId, ses.ExaminationSessionId });

        builder.Entity<GradingSessionStudentSubmission>()
            .HasKey(join => new { join.SubmissionId, join.GradingSessionId });

        builder.Entity<StudentExaminationSession>()
            .HasOne(ses => ses.Student)
            .WithMany(s => s.StudentExaminationSessions)
            .HasForeignKey(ses => ses.StudentId);

        builder.Entity<StudentExaminationSession>()
            .HasOne(ses => ses.ExaminationSession)
            .WithMany(es => es.StudentExaminationSessions)
            .HasForeignKey(ses => ses.ExaminationSessionId);

        base.OnModelCreating(builder);
    }

    // InMemory has no transactions; a test sets this to make the commit fail.
    public Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? Transaction { get; set; }

    public Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction?> BeginTransactionAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(Transaction);
}

public static class TestDbContextFactory
{
    public static TestDbContext Create(string dbName)
    {
        var options = new DbContextOptionsBuilder<TestDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;
        var context = new TestDbContext(options);
        context.Database.EnsureCreated();
        return context;
    }
}
