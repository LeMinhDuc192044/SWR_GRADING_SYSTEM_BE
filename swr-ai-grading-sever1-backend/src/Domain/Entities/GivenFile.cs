
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Domain.Entities;

[Table("given_file")]
public class GivenFile
{
    [Key]
    [Column("given_file_id")]
    public Guid GivenFileId { get; set; } = Guid.NewGuid();

    [Required]
    [MaxLength(255)]
    [Column("display_name")]
    public string DisplayName { get; set; } = string.Empty;

    [Required]
    [Column("storage_path")]
    public string StoragePath { get; set; } = string.Empty;

    [Required]
    [Column("version")]
    public int Version { get; set; }

    [Required]
    [Column("is_current")]
    public bool IsCurrent { get; set; }

    [Required]
    [Column("created_date")]
    public DateTime CreatedDate { get; set; }

    [Required]
    [Column("uploaded_by_id")]
    public Guid UploadedById { get; set; }

    [ForeignKey(nameof(UploadedById))]
    public Staff UploadedBy { get; set; } = null!;

    public ICollection<Examination> Examinations { get; set; } = [];
}
