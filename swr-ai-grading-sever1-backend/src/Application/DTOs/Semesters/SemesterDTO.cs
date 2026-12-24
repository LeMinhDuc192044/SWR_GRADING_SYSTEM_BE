using Domain.Enums;
using Application.Common;
using Application.DTOs.Examinations;

namespace Application.DTOs.Semesters;
public class SemesterDTO
{
    public Guid SemesterId { get; set; }
    public string SemesterCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public DateTime CreatedDay { get; set; }
    public DateTime UpdatedDay { get; set; }
    public SemesterStatus Status { get; set; }
}

public sealed class SemesterDetailDTO : SemesterDTO
{
    public IReadOnlyList<ExaminationDTO> Examinations { get; set; } = [];
    public IReadOnlyList<SemesterPaperSetDTO> PaperSets { get; set; } = [];
}

public sealed class SemesterPaperSetDTO
{
    public Guid PaperSetId { get; set; }
    public string PaperSetCode { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public int TotalQuestions { get; set; }
    public PaperSetStatus Status { get; set; }
    public Guid? ExaminationId { get; set; }
    public DateTime CreatedDate { get; set; }
    public DateTime UpdatedDate { get; set; }
    public string? FileQuestionDocs { get; set; }
    public string? FileAnswerRubric { get; set; }
}

public class CreateSemesterRequest
{
    public string SemesterCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public SemesterStatus Status { get; set; }
}

public class UpdateSemesterRequest
{
    public string? SemesterCode { get; set; }
    public string? Name { get; set; }
    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public SemesterStatus? Status { get; set; }
}

public class UpdateSemesterStatusRequest
{
    public SemesterStatus Status { get; set; }
}

public sealed class AddStudentToSemesterRequest
{
    public string StudentCode { get; set; } = string.Empty;
    public string StudentName { get; set; } = string.Empty;
    public string StudentEmail { get; set; } = string.Empty;
    public DateOnly StudentBirthday { get; set; }
    public string Major { get; set; } = string.Empty;
    public string MonitorCode { get; set; } = string.Empty;
    public string MonitorName { get; set; } = string.Empty;
    public string MonitorEmail { get; set; } = string.Empty;
    public DateOnly MonitorBirthday { get; set; }
}

public sealed class StudentSemesterDTO
{
    public Guid StudentId { get; set; }
    public Guid SemesterId { get; set; }
    public string StudentCode { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string LecturerName { get; set; } = string.Empty;
    public string LecturerCode { get; set; } = string.Empty;
}

public sealed class SemesterPurgeResultDto
{
    public Guid SemesterId { get; set; }
    public string SemesterCode { get; set; } = string.Empty;
    public int Examinations { get; set; }
    public int ExaminationSessions { get; set; }
    /// <summary>Paper sets removed together with the semester's examinations and sessions.</summary>
    public int PaperSetsDeleted { get; set; }
    public int GradingSessions { get; set; }
    public int Assignments { get; set; }
    public int Submissions { get; set; }
    public int ParsedAnswers { get; set; }
    public int GradingHistories { get; set; }
    public int Applications { get; set; }
    public int StudentSemesters { get; set; }
    public int StoredFilesDeleted { get; set; }
    public int StoredFilesFailed { get; set; }
    public List<string> StorageErrors { get; set; } = [];
}

/// <summary>
/// A semester with its examinations, and under each examination its sessions.
/// </summary>
public sealed class SemesterOverviewDTO
{
    public Guid SemesterId { get; set; }
    public string SemesterCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public IReadOnlyList<SemesterOverviewExaminationDTO> Examinations { get; set; } = [];
}

public sealed class SemesterOverviewExaminationDTO
{
    public Guid ExaminationId { get; set; }
    public string Name { get; set; } = string.Empty;
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public IReadOnlyList<SemesterOverviewSessionDTO> Sessions { get; set; } = [];
}

public sealed class SemesterOverviewSessionDTO
{
    public Guid ExaminationSessionId { get; set; }
    public string ExaminationCode { get; set; } = string.Empty;
    public DateOnly StartDate { get; set; }
    public TimeOnly StartTime { get; set; }
}

public sealed class StudentSemesterImportResultDto
{
    /// <summary>
    /// True when the call was only a preview: nothing was written, the counts and lists show what
    /// the import would do.
    /// </summary>
    public bool IsPreview { get; set; }
    public int TotalRows { get; set; }
    public int SuccessCount { get; set; }
    public int FailureCount { get; set; }
    public int ErrorCount => Errors.TotalCount;
    /// <summary>Failed rows, paged by the request page and pageSize.</summary>
    public PagedResult<StudentSemesterImportErrorDto> Errors { get; set; } = new();
    /// <summary>Students imported (or importable in a preview), paged by the request page and pageSize.</summary>
    public PagedResult<StudentSemesterDTO> ImportedStudents { get; set; } = new();
}

public sealed class StudentSemesterImportErrorDto
{
    public int RowIndex { get; set; }
    public string? StudentCode { get; set; }
    public string? StaffCode { get; set; }
    public string Reason { get; set; } = string.Empty;
}
