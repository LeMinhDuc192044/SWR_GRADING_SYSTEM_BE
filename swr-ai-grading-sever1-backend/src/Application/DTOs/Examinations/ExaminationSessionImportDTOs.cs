using System.ComponentModel.DataAnnotations;
using Application.Common;
using Microsoft.AspNetCore.Http;
using Domain.Enums;


namespace Application.DTOs.Examinations;

public sealed class ExaminationSessionImportResultDTO
{
    public ExaminationSessionDTO Session { get; set; } = null!;
    public int TotalRows { get; set; }
    public int ImportedStudents { get; set; }
    public int ErrorCount => Errors.TotalCount;
    /// <summary>Students imported in the session, paged by the request page and pageSize.</summary>
    public PagedResult<ExaminationSessionImportStudentDTO> Students { get; set; } = new();
    /// <summary>Rows that failed with the student code and message, paged by the request page and pageSize.</summary>
    public PagedResult<StudentImportErrorDTO> Errors { get; set; } = new();
}

public sealed class StudentImportErrorDTO
{
    public int Row { get; set; }                       // Excel row number (header row counts)
    public string StudentCode { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

public sealed class CreateExaminationSessionFromExcelForm
{
    [Required] public string ExaminationCode { get; set; } = string.Empty;
    public DateOnly StartDate { get; set; }
    public TimeOnly StartTime { get; set; }
    public ExaminationSessionStatus Status { get; set; }
    public Guid? PaperSetId { get; set; }
    [Required] public IFormFile File { get; set; } = null!;
}

/// <summary>
/// Dry run of the Excel import: the students that would be added to the session and every row that
/// would be skipped. Nothing is written to the database.
/// </summary>
public sealed class ExaminationSessionImportPreviewDTO
{
    public Guid ExaminationId { get; set; }
    public int TotalRows { get; set; }
    public int ValidStudentCount => Students.TotalCount;
    public int ErrorCount => Errors.TotalCount;
    /// <summary>Students that can be imported, paged by the request page and pageSize.</summary>
    public PagedResult<ExaminationSessionImportStudentDTO> Students { get; set; } = new();
    /// <summary>Rows that failed with the student code and message, paged by the request page and pageSize.</summary>
    public PagedResult<StudentImportErrorDTO> Errors { get; set; } = new();
}

public sealed class ExaminationSessionImportStudentDTO
{
    public int Row { get; set; }
    public Guid StudentId { get; set; }
    public string StudentCode { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
}

/// <summary>
/// The students of one examination session and whether they have a submission in it yet.
/// </summary>
public sealed class ExaminationSessionMissingSubmissionsDTO
{
    public Guid ExaminationSessionId { get; set; }
    public string ExaminationCode { get; set; } = string.Empty;
    public int TotalStudents { get; set; }
    public int SubmittedCount { get; set; }
    public int MissingCount { get; set; }
    public IReadOnlyList<ExaminationSessionSubmissionStudentDTO> MissingStudents { get; set; } = [];
    public IReadOnlyList<ExaminationSessionSubmissionStudentDTO> SubmittedStudents { get; set; } = [];
}

public sealed class ExaminationSessionSubmissionStudentDTO
{
    public Guid StudentId { get; set; }
    public string StudentCode { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    /// <summary>Null when the student has no submission in the session yet.</summary>
    public Guid? SubmissionId { get; set; }
}

/// <summary>
/// Result of importing student codes from an Excel file into the roster of one examination session.
/// </summary>
public sealed class ExaminationSessionStudentImportResultDTO
{
    public Guid ExaminationSessionId { get; set; }
    public int TotalRows { get; set; }
    public int ImportedCount { get; set; }
    public int SkippedCount { get; set; }
    public int ErrorCount => Errors.Count;
    public List<ExaminationSessionImportStudentDTO> ImportedStudents { get; set; } = [];
    public List<StudentImportErrorDTO> Errors { get; set; } = [];
}