using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Domain.Entities;

[Table("diagrams")]
public class Diagram
{
    [Key]
    [Column("diagram_id")]
    public Guid DiagramId { get; set; } = Guid.NewGuid();

    [Required]
    [Column("name")]
    public string Name { get; set; } = string.Empty;

    [Column("description")]
    public string? Description { get; set; }

    // [Required]
    // [Column("version")]
    // public int Version { get; set; } = 1;

    // [Required]
    // [Column("is_current")]
    // public bool IsCurrent { get; set; } = true;

    public ICollection<DiagramElement> Elements { get; set; } = [];
}