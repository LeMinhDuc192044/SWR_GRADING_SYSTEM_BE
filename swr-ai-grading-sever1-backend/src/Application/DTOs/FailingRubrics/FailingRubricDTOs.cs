namespace Application.DTOs.FailingRubrics;

public class FailingRubricDTO
{
    public Guid FailingRubricId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string? FileDescription { get; set; }
    public int Version { get; set; }
    public bool IsCurrent { get; set; }
    public DateTime CreatedDate { get; set; }
    public Guid UploadedById { get; set; }
    public string UploadedByName { get; set; } = string.Empty;
    public int CriteriaCount { get; set; }
}

public sealed class FailingCriteriaDTO
{
    public Guid FailingCriteriaId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Area { get; set; } = string.Empty;
    public string FailingDescription { get; set; } = string.Empty;
    public string Consequence { get; set; } = string.Empty;
    public DateTime CreatedDate { get; set; }
}

public sealed class FailingRubricDetailDTO : FailingRubricDTO
{
    public List<FailingCriteriaDTO> Criteria { get; set; } = [];
}
