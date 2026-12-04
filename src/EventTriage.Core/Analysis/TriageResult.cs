using EventTriage.Core.Health;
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

    /// <summary>Events hidden by the known-harmless list. Not in <see cref="Events"/>, counts or summaries.</summary>
    public IReadOnlyList<TriageEvent> IgnoredEvents { get; init; } = [];

    /// <summary>Groups built from both visible and ignored events, for "Show harmless".</summary>
    public IReadOnlyList<EventGroup>? GroupsIncludingIgnored { get; init; }

    /// <summary>"DistributedCOM 10016 x20, ESENT 455 x3", most frequent first.</summary>
    public string IgnoredSummary(int max = 4)
    {
        var parts = IgnoredEvents
            .GroupBy(e => (e.DisplaySource, e.EventId))
            .OrderByDescending(g => g.Count())
            .Select(g => $"{g.Key.DisplaySource} {g.Key.EventId} x{g.Count()}")
            .ToList();
        return parts.Count <= max ? string.Join(", ", parts) : string.Join(", ", parts.Take(max)) + $", +{parts.Count - max} more";
    }
    public required IReadOnlyList<CategorySummary> Categories { get; init; }
    public IReadOnlyList<LogCollectionStatus> LogStatuses { get; init; } = [];

    public required string TopIssuesLine { get; init; }

    /// <summary>Machine health checks (free space, SMART, pending reboot...). Empty if not collected.</summary>
    public IReadOnlyList<HealthCheck> Health { get; init; } = [];

    /// <summary>Crash dumps, stability index and recent software changes. Null if not collected.</summary>
    public EventTriage.Core.Crashes.CrashInsight? Crashes { get; init; }

    /// <summary>Graphics adapters, live dumps and vendor logs. Null if not collected.</summary>
    public EventTriage.Core.Gpu.GpuInsight? Gpu { get; init; }

    /// <summary>Conclusions drawn across sources (restarts paired with their cause, GPU trouble, driver changes).</summary>
    public IReadOnlyList<Finding> Findings { get; init; } = [];

    /// <summary>Boots, restarts, crashes, updates, driver and software installs and serious issues, newest first.</summary>
    public IReadOnlyList<TimelineEntry> Timeline { get; init; } = [];

    /// <summary>App crashes and hangs grouped by program and faulting module, most first.</summary>
    public IReadOnlyList<AppCrashGroup> AppCrashes { get; init; } = [];

    /// <summary>"Kernel-EventTracing 2 x5, SideBySide 33 x2", for events no rule or ignore entry matched.</summary>
    public string UnmatchedSummary(int max = 5)
    {
        var parts = Events.Where(e => e.Flag is null)
            .GroupBy(e => (e.DisplaySource, e.EventId))
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key.DisplaySource, StringComparer.OrdinalIgnoreCase)
            .Select(g => $"{g.Key.DisplaySource} {g.Key.EventId} x{g.Count()}")
            .ToList();
        return parts.Count <= max ? string.Join(", ", parts) : string.Join(", ", parts.Take(max)) + $", +{parts.Count - max} more";
    }

    public int FlaggedCount => Events.Count(e => e.Flag is not null);

    /// <summary>Worst of the event categories and the known health checks.</summary>
    public StatusColor OverallStatus
    {
        get
        {
            var events = Categories.Count == 0 ? StatusColor.Green : Categories.Max(c => c.Status);
            return HealthEvaluator.Worst(Health) is StatusColor h && h > events ? h : events;
        }
    }
}
