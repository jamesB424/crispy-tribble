using EventTriage.Core.Models;

namespace EventTriage.Core.Analysis;

/// <summary>Everything the UI and exporters need from one scan.</summary>
public sealed class TriageResult
{
    public required MachineInfo Machine { get; init; }
    public required TimeWindow Window { get; init; }
    public required DateTime CollectedAt { get; init; }
    public bool IsElevated { get; init; }
    public required IReadOnlyList<TriageEvent> Events { get; init; }
    public required IReadOnlyList<EventGroup> Groups { get; init; }
    public required IReadOnlyList<CategorySummary> Categories { get; init; }
    public IReadOnlyList<LogCollectionStatus> LogStatuses { get; init; } = [];

    public required string TopIssuesLine { get; init; }

    public int FlaggedCount => Events.Count(e => e.Flag is not null);
    public StatusColor OverallStatus => Categories.Count == 0 ? StatusColor.Green : Categories.Max(c => c.Status);
}
