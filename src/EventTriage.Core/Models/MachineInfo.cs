namespace EventTriage.Core.Models;

/// <summary>Facts about the scanned machine, used in the ticket summary and reports.</summary>
public sealed record MachineInfo
{
    public required string ComputerName { get; init; }
    public string OsDescription { get; init; } = "Unknown";
    public string OsBuild { get; init; } = "Unknown";
    public TimeSpan? Uptime { get; init; }
    public DateTime? LastBoot { get; init; }
    public bool IsRemote { get; init; }

    /// <summary>The scan read saved .evtx files rather than a live computer.</summary>
    public bool IsFromFile { get; init; }
}
