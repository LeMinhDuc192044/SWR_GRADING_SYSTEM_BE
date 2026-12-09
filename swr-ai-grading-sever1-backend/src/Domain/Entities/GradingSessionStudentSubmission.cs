
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Domain.Enums;

namespace Domain.Entities;

[Table("grading_session_student_submission")]
public class GradingSessionStudentSubmission
{
    [Required]
    [Column("submission_id")]
    public Guid SubmissionId { get; set; }

    [ForeignKey(nameof(SubmissionId))]
    public StudentSubmission StudentSubmission { get; set; } = null!;

    [Required]
    [Column("grading_session_id")]
    public Guid GradingSessionId { get; set; }

    [ForeignKey(nameof(GradingSessionId))]
    public GradingSession GradingSession { get; set; } = null!;

    [Required]
    [Column("grading_session_type")]
    public GradingSessionType GradingSessionType { get; set; }

    [Required]
    [Column("submission_status")]
    public SubmissionStatus SubmissionStatus { get; set; }
}
