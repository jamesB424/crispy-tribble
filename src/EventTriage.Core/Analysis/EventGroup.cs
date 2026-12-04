using EventTriage.Core.Models;

namespace EventTriage.Core.Analysis;

/// <summary>Events from one source, for the main grouped view.</summary>
public sealed class EventGroup
{
    public EventGroup(string source, IReadOnlyList<TriageEvent> events)
    {
        Source = source;
        Events = events.OrderByDescending(e => e.TimeCreated).ToList();
        Count = Events.Count;
        LastSeen = Events.Count > 0 ? Events[0].TimeCreated : DateTime.MinValue;
        HighestLevel = Events.Count > 0 ? Events.Min(e => e.Level) : EventLevelKind.Unknown;
        Logs = Events.Select(e => e.LogName).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToList();
        Categories = Events.Where(e => e.Flag is not null).Select(e => e.Flag!.Category)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        HighestRuleSeverity = Events.Where(e => e.Flag is not null).Select(e => (RuleSeverity?)e.Flag!.Severity).Max();
    }

    public string Source { get; }
    public IReadOnlyList<TriageEvent> Events { get; }
    public int Count { get; }
    public DateTime LastSeen { get; }
    public EventLevelKind HighestLevel { get; }
    public IReadOnlyList<string> Logs { get; }
    public IReadOnlyList<string> Categories { get; }
    public RuleSeverity? HighestRuleSeverity { get; }
    public bool IsFlagged => Categories.Count > 0;

    /// <summary>Every event in the group is on the known-harmless list.</summary>
    public bool IsAllIgnored => Events.Count > 0 && Events.All(e => e.Ignored is not null);
}
