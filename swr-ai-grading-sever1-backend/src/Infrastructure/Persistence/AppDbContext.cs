using Application.Common.Interfaces;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Persistence;

public class AppDbContext : DbContext, IApplicationDbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options)
        : base(options)
    {
    }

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
        builder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        builder.Entity<Staff>()
            .HasIndex(staff => staff.StaffCode)
            .IsUnique();

        // One API key belongs to one AI model row; rows without a key are exempt.
        builder.Entity<AiModel>()
            .HasIndex(model => model.ApiKey)
            .IsUnique()
            .HasFilter("api_key <> ''")
            .HasDatabaseName("ix_ai_models_api_key");

        builder.Entity<StudentSemester>()
            .HasKey(studentSemester => new { studentSemester.StudentId, studentSemester.SemesterId });

        builder.Entity<StudentSemester>()
            .HasOne(studentSemester => studentSemester.Student)
            .WithMany(student => student.StudentSemesters)
            .HasForeignKey(studentSemester => studentSemester.StudentId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<StudentSemester>()
            .HasOne(studentSemester => studentSemester.Semester)
            .WithMany(semester => semester.StudentSemesters)
            .HasForeignKey(studentSemester => studentSemester.SemesterId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<StudentExaminationSession>()
            .HasKey(join => new { join.StudentId, join.ExaminationSessionId });

        builder.Entity<GradingSessionStudentSubmission>()
            .HasKey(join => new { join.SubmissionId, join.GradingSessionId });

        builder.Entity<StudentExaminationSession>()
            .HasOne(join => join.Student)
            .WithMany()
            .HasForeignKey(join => join.StudentId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<StudentExaminationSession>()
            .HasOne(join => join.ExaminationSession)
            .WithMany(session => session.StudentExaminationSessions)
            .HasForeignKey(join => join.ExaminationSessionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<StudentSubmission>()
            .HasMany(submission => submission.ParsedAnswers)
            .WithOne(answer => answer.Submission)
            .HasForeignKey(answer => answer.SubmissionId)
            .IsRequired();

        // A diagram element is a template shared by every submission, so many parsed answers
        // (one per submission) may point at the same element.
        builder.Entity<SubmissionParsedAnswer>()
            .HasOne(answer => answer.Element)
            .WithMany(element => element.ParsedAnswers)
            .HasForeignKey(answer => answer.ElementId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.Entity<SubmissionGradingHistory>()
            .HasOne(e => e.Submission)
            .WithMany(s => s.SubmissionGradingHistories)
            .HasForeignKey(e => e.SubmissionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<SubmissionItemDetail>()
            .HasOne(d => d.SubmissionGradingHistory)
            .WithMany(e => e.Details)
            .HasForeignKey(d => d.EvaluationId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<SubmissionItemDetail>()
            .HasOne(d => d.ParsedAnswer)
            .WithMany(pa => pa.EvaluationDetails)
            .HasForeignKey(d => d.ParsedAnswerId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<Assignment>()
            .HasOne(assignment => assignment.Staff)
            .WithMany(staff => staff.Assignments)
            .HasForeignKey(assignment => assignment.StaffId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<Assignment>()
            .HasOne(assignment => assignment.GradingSession)
            .WithMany(session => session.Assignments)
            .HasForeignKey(assignment => assignment.GradingSessionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<Assignment>()
            .HasOne(assignment => assignment.Submission)
            .WithMany(submission => submission.Assignments)
            .HasForeignKey(assignment => assignment.SubmissionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<StudentSubmission>()
            .HasOne(ss => ss.UploadedBy)
            .WithMany(s => s.UploadedSubmissions)
            .HasForeignKey(ss => ss.UploadedById)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<ExaminationSession>()
            .HasOne(session => session.Examination)
            .WithMany(examination => examination.StudentExaminations)
            .HasForeignKey(session => session.ExaminationId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<ExaminationSession>()
            .HasOne(session => session.Semester)
            .WithMany()
            .HasForeignKey(session => session.SemesterId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<ExaminationSession>()
            .HasOne(session => session.PaperSet)
            .WithMany(paperSet => paperSet.ExaminationSessions)
            .HasForeignKey(session => session.PaperSetId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.Entity<StudentExaminationSession>(entity =>
        {
            entity.ToTable("student_examination_sessions");

            entity.HasKey(x => new
            {
                x.StudentId,
                x.ExaminationSessionId
            });

            entity.HasOne(x => x.Student)
                .WithMany(x => x.StudentExaminationSessions)
                .HasForeignKey(x => x.StudentId);

            entity.HasOne(x => x.ExaminationSession)
                .WithMany(x => x.StudentExaminationSessions)
                .HasForeignKey(x => x.ExaminationSessionId);
        });

        // At most one given file is current at a time.
        builder.Entity<GivenFile>()
            .HasIndex(file => file.IsCurrent)
            .IsUnique()
            .HasFilter("is_current");
        builder.Entity<GivenFile>()
            .HasIndex(file => file.Version)
            .IsUnique();

        base.OnModelCreating(builder);
    }

    public async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction?> BeginTransactionAsync(CancellationToken cancellationToken = default)
    {
        if (Database.ProviderName?.EndsWith("InMemory", StringComparison.OrdinalIgnoreCase) == true)
            return null;
        return await Database.BeginTransactionAsync(cancellationToken);
    }
}
