namespace Application.DTOs.Reports;

/// <summary>
/// DTO chứa stream và thông tin file xuất báo cáo bảng điểm Excel
/// </summary>
public sealed class ExportReportFileDto
{
    public byte[] FileBytes { get; set; } = [];
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
}

/// <summary>
/// Tùy chọn lọc, sắp xếp và giới hạn số dòng khi xuất bảng điểm Excel.
/// </summary>
public sealed class ExportExaminationScoresOptions
{
    public Guid? ExaminationSessionId { get; set; }
    public bool OnlyFinalized { get; set; }
    public string? SortBy { get; set; }
    public string? SortOrder { get; set; }
    public int? Limit { get; set; }
}
