using EventTriage.Core.Models;

namespace EventTriage.Core.Analysis;

/// <summary>One flagged category on the dashboard.</summary>
public sealed class CategorySummary
{
    public required string Category { get; init; }
    public int Count { get; init; }
    public DateTime? LastSeen { get; init; }
    public RuleSeverity? HighestSeverity { get; init; }
    public StatusColor Status { get; init; }

    /// <summary>Per-rule breakdown, most serious first.</summary>
    public IReadOnlyList<IssueSummary> Issues { get; init; } = [];
}

/// <summary>Count of events for a single rule (e.g. "Bad block on disk x3").</summary>
public sealed class IssueSummary
{
    public required TriageRule Rule { get; init; }
    public int Count { get; init; }
    public DateTime LastSeen { get; init; }
    public bool Escalated { get; init; }

    /// <summary>Distinct detail strings (accounts, services, apps...), most frequent first.</summary>
    public IReadOnlyList<(string Detail, int Count)> TopDetails { get; init; } = [];

    public string Title => Rule.DisplayTitle;
    public RuleSeverity EffectiveSeverity => Escalated ? RuleSeverity.Critical : Rule.Severity;
}
