namespace Application.DTOs.GivenFiles;

public sealed class GivenFileDTO
{
    public Guid GivenFileId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public int Version { get; set; }
    public bool IsCurrent { get; set; }
    public DateTime CreatedDate { get; set; }
    public Guid UploadedById { get; set; }
    public string UploadedByName { get; set; } = string.Empty;
}

public sealed class SetExaminationGivenFileRequest
{
    public Guid GivenFileId { get; set; }
}
