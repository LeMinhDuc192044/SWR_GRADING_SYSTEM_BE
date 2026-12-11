namespace Application.DTOs.Grading;

/// <summary>
/// Outcome of grading every unfinished assignment of one monitor, one submission per item.
/// </summary>
public sealed class BulkGradeResultDto
{
    public Guid MonitorId { get; set; }

    /// <summary>Number of assignments picked for grading.</summary>
    public int Total { get; set; }

    public int Graded { get; set; }

    public int Failed { get; set; }

    /// <summary>True when the run stopped before the last item, e.g. when the AI quota ran out.</summary>
    public bool StoppedEarly { get; set; }

    public string? StoppedReason { get; set; }

    public int Remaining => Total - Items.Count;

    public List<BulkGradeItemDto> Items { get; set; } = [];
}

public sealed class BulkGradeItemDto
{
    public Guid AssignmentId { get; set; }

    public Guid SubmissionId { get; set; }

    public bool Success { get; set; }

    public Guid? HistoryId { get; set; }

    public decimal? TotalScore { get; set; }

    public string? Error { get; set; }

    public string? ErrorCode { get; set; }
}
