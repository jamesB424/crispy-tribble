namespace EventTriage.Core.Models;

public enum LogOutcome
{
    Success,
    /// <summary>Skipped on purpose, e.g. Security log when not elevated.</summary>
    Skipped,
    AccessDenied,
    NotFound,
    Failed,
}

/// <summary>Per-log result, so one failing log doesn't hide the others.</summary>
public sealed record LogCollectionStatus(string LogName, LogOutcome Outcome, int EventCount, string? Message = null)
{
    public int MalformedCount { get; init; }
    public bool Truncated { get; init; }
}
