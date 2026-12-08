namespace Application.DTOs.Statuses;

/// <summary>
/// How many records a date driven status synchronisation pass moved, for the day it ran on.
/// </summary>
public class StatusSyncResultDto
{
    public DateOnly Today { get; set; }

    public int SemestersUpdated { get; set; }

    public int ExaminationsUpdated { get; set; }

    public int ExaminationSessionsUpdated { get; set; }

    public int AssignmentsUpdated { get; set; }

    public int TotalUpdated =>
        SemestersUpdated + ExaminationsUpdated + ExaminationSessionsUpdated + AssignmentsUpdated;
}
