namespace Application.Common;

/// <summary>
/// Statuses in this system describe a workflow step, so an update may only move an entity on to the
/// same or a later status (for example Upcoming -> Active -> Closed). Moving back (Closed -> Active)
/// is rejected instead of silently rewriting history.
/// The enum values are declared in workflow order for every status enum.
/// </summary>
public static class StatusTransition
{
    public static bool IsForward<TStatus>(TStatus current, TStatus next)
        where TStatus : struct, Enum
        => Convert.ToInt32(next) >= Convert.ToInt32(current);

    public static string BuildErrorMessage<TStatus>(string entity, TStatus current, TStatus next)
        where TStatus : struct, Enum
        => $"Cannot change {entity} status backwards from '{current}' to '{next}'. A status can only move forward.";
}
