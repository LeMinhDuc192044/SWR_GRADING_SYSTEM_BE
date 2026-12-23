
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Domain.Entities;

[Table("failing_rubrics")]
public class FailingRubric
{
    [Key]
    [Column("failing_rubric_id")]
    public Guid FailingRubricId { get; set; } = Guid.NewGuid();

    [Required]
    [Column("file_url")]
    public string FileUrl { get; set; } = string.Empty;

    [Required]
    [Column("created_date")]
    public DateTime CreatedDate { get; set; }

    [Required]
    [MaxLength(255)]
    [Column("file_name")]
    public string FileName { get; set; } = string.Empty;

    [Column("file_description")]
    public string? FileDescription { get; set; }

    [Required]
    [Column("version")]
    public int Version { get; set; }

    [Required]
    [Column("is_current")]
    public bool IsCurrent { get; set; }

    [Required]
    [Column("uploaded_by_id")]
    public Guid UploadedById { get; set; }

    [ForeignKey(nameof(UploadedById))]
    public Staff UploadedBy { get; set; } = null!;

    [Column("ExaminationId")]
    public Guid? ExaminationId { get; set; }

    [ForeignKey(nameof(ExaminationId))]
    public Examination? Examination { get; set; }

    public ICollection<FailingCriteria> FailingCriteria { get; set; } = [];
}
