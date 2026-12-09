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
    [Column("updated_date")]
    public DateTime UpdatedDate { get; set; }

    [Required]
    [MaxLength(255)]
    [Column("file_name")]
    public string FileName { get; set; } = string.Empty;

    [Column("file_description")]
    public string? FileDescription { get; set; }

    [Required]
    [Column("examination_id")]
    [ForeignKey(nameof(Examination))]
    public Guid ExaminationId { get; set; }

    public Examination Examination { get; set; } = null!;

    public ICollection<FailingCriteria> FailingCriteria { get; set; } = [];
}
