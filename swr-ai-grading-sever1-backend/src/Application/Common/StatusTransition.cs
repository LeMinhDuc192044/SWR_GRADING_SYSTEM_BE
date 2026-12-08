using Domain.Enums;

namespace Application.Common;

/// <summary>
/// A status describes a workflow step, so an update may only move an entity on to a later step.
/// Moving back (Closed -> Active) is rejected instead of silently rewriting history.
/// Linear workflows use <see cref="IsForward{TStatus}"/>, which reads the enum order (declare those
/// enums in workflow order). Workflows with side states (AssignmentStatus.OVERDUE,
/// PaperSetStatus.Archived/Failed) use the explicit maps through <see cref="IsAllowed(AssignmentStatus, AssignmentStatus)"/>
/// and <see cref="IsAllowed(PaperSetStatus, PaperSetStatus)"/>, because their enum order is not a stage order.
/// Keeping the current status is always allowed (a no-op).
/// </summary>
public static class StatusTransition
{
    private static readonly IReadOnlyDictionary<AssignmentStatus, AssignmentStatus[]> AssignmentMap =
        new Dictionary<AssignmentStatus, AssignmentStatus[]>
        {
            [AssignmentStatus.IN_PROGRESS] = [AssignmentStatus.COMPLETED, AssignmentStatus.OVERDUE],
            [AssignmentStatus.COMPLETED] = [AssignmentStatus.GRADED],
            [AssignmentStatus.OVERDUE] = [AssignmentStatus.COMPLETED],
            [AssignmentStatus.GRADED] = []
        };

    private static readonly IReadOnlyDictionary<PaperSetStatus, PaperSetStatus[]> PaperSetMap =
        new Dictionary<PaperSetStatus, PaperSetStatus[]>
        {
            [PaperSetStatus.Processing] = [PaperSetStatus.Ready, PaperSetStatus.Failed, PaperSetStatus.Archived],
            [PaperSetStatus.Ready] = [PaperSetStatus.Used, PaperSetStatus.Failed, PaperSetStatus.Archived],
            [PaperSetStatus.Used] = [PaperSetStatus.Archived],
            [PaperSetStatus.Failed] = [PaperSetStatus.Processing, PaperSetStatus.Ready, PaperSetStatus.Archived],
            [PaperSetStatus.Archived] = []
        };

    public static bool IsForward<TStatus>(TStatus current, TStatus next)
        where TStatus : struct, Enum
        => Convert.ToInt32(next) >= Convert.ToInt32(current);

    public static bool IsAllowed(AssignmentStatus current, AssignmentStatus next)
        => IsAllowed(AssignmentMap, current, next);

    public static bool IsAllowed(PaperSetStatus current, PaperSetStatus next)
        => IsAllowed(PaperSetMap, current, next);

    public static IReadOnlyList<AssignmentStatus> AllowedNext(AssignmentStatus current)
        => AllowedNext(AssignmentMap, current);

    public static IReadOnlyList<PaperSetStatus> AllowedNext(PaperSetStatus current)
        => AllowedNext(PaperSetMap, current);

    public static string BuildErrorMessage<TStatus>(string entity, TStatus current, TStatus next)
        where TStatus : struct, Enum
        => $"Cannot change {entity} status backwards from '{current}' to '{next}'. A status can only move forward.";

    public static string BuildErrorMessage<TStatus>(
        string entity, TStatus current, TStatus next, IReadOnlyList<TStatus> allowedNext)
        where TStatus : struct, Enum
        => allowedNext.Count == 0
            ? $"Cannot change {entity} status from '{current}' to '{next}'. '{current}' is a final status."
            : $"Cannot change {entity} status from '{current}' to '{next}'. Allowed next statuses: {string.Join(", ", allowedNext)}.";

    private static bool IsAllowed<TStatus>(
        IReadOnlyDictionary<TStatus, TStatus[]> map, TStatus current, TStatus next)
        where TStatus : struct, Enum
        => current.Equals(next) || (map.TryGetValue(current, out var allowed) && Array.IndexOf(allowed, next) >= 0);

    private static IReadOnlyList<TStatus> AllowedNext<TStatus>(
        IReadOnlyDictionary<TStatus, TStatus[]> map, TStatus current)
        where TStatus : struct, Enum
        => map.TryGetValue(current, out var allowed) ? allowed : [];
}
