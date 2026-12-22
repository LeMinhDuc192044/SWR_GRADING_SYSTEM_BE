
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Domain.Entities;

[Table("failing_criteria")]
public class FailingCriteria
{
    [Key]
    [Column("failing_criteria_id")]
    public Guid FailingCriteriaId { get; set; } = Guid.NewGuid();

    [Required]
    [Column("failing_description")]
    public string FailingDescription { get; set; } = string.Empty;

    [Required]
    [Column("created_date")]
    public DateTime CreatedDate { get; set; }

    [Required]
    [MaxLength(255)]
    [Column("area")]
    public string Area { get; set; } = string.Empty;

    [Required]
    [Column("consequence")]
    public string Consequence { get; set; } = string.Empty;

    [Required]
    [MaxLength(50)]
    [Column("code")]
    public string Code { get; set; } = string.Empty;

    [Required]
    [Column("failing_rubric_id")]
    [ForeignKey(nameof(FailingRubric))]
    public Guid FailingRubricId { get; set; }

    public FailingRubric FailingRubric { get; set; } = null!;
}
