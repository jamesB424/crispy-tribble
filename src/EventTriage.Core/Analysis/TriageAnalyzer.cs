using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Core.Analysis;

/// <summary>Applies rules, groups events by source and builds the dashboard summary.</summary>
public sealed class TriageAnalyzer(RuleEngine engine)
{
    public RuleEngine Engine { get; } = engine;

    public TriageResult Analyze(
        IEnumerable<TriageEvent> collected,
        MachineInfo machine,
        TimeWindow window,
        DateTime collectedAt,
        bool isElevated = false,
        IReadOnlyList<LogCollectionStatus>? logStatuses = null,
        IReadOnlyList<EventTriage.Core.Health.HealthCheck>? health = null,
        EventTriage.Core.Crashes.CrashInsight? crashes = null,
        EventTriage.Core.Gpu.GpuInsight? gpu = null)
    {
        if (crashes is not null)
            health = [.. health ?? [], .. EventTriage.Core.Crashes.CrashEvaluator.Checks(crashes)];
        if (gpu is not null)
            health = [.. health ?? [], .. EventTriage.Core.Gpu.GpuEvaluator.Checks(gpu, collectedAt)];
        var events = new List<TriageEvent>();
        var ignored = new List<TriageEvent>();
        var markers = new List<TriageEvent>();
        var normalBoots = new List<TriageEvent>();
        foreach (var e in collected)
        {
            e.Flag = Engine.Match(e);
            e.Ignored = null;
            // Boots, updates, driver installs: only for the timeline, never counted as issues.
            if (e.Flag is null && TimelineMarkers.IsMarker(e))
            {
                markers.Add(e);
                continue;
            }
            // Rule IDs are collected at any level (e.g. WHEA 19 is a Warning), so drop non-error events
            // that turned out not to match a rule; they'd only be noise.
            if (e.Flag is null && e.Level is not (EventLevelKind.Critical or EventLevelKind.Error))
            {
                if (e.EventId == 100) normalBoots.Add(e); // still gives the slow startup finding its boot time
                continue;
            }

            if (e.Flag is null && Engine.MatchIgnore(e) is { } ignore)
            {
                e.Ignored = ignore;
                ignored.Add(e);
            }
            else
            {
                events.Add(e);
            }
        }

        var groups = BuildGroups(events);

        var categories = BuildCategories(events);
        var appCrashes = AppCrashAnalyzer.Build(events);
        IReadOnlyList<Finding> findings = [.. FindingsBuilder.Build(events, crashes, gpu, hidden: [.. ignored, .. normalBoots], health: health), .. AppCrashAnalyzer.Findings(appCrashes)];

        return new TriageResult
        {
            Machine = machine,
            Window = window,
            CollectedAt = collectedAt,
            IsElevated = isElevated,
            Events = events,
            Groups = groups,
            IgnoredEvents = ignored,
            GroupsIncludingIgnored = ignored.Count == 0 ? groups : BuildGroups(events.Concat(ignored)),
            Categories = categories,
            LogStatuses = logStatuses ?? [],
            Health = health ?? [],
            Crashes = crashes,
            Gpu = gpu,
            Findings = findings,
            AppCrashes = appCrashes,
            Timeline = TimelineBuilder.Build(markers, events, crashes, gpu),
            TopIssuesLine = BuildTopIssuesLine(categories, health ?? [], findings: findings),
        };
    }

    private static List<EventGroup> BuildGroups(IEnumerable<TriageEvent> events) =>
        events
            .GroupBy(e => e.DisplaySource, StringComparer.OrdinalIgnoreCase)
            .Select(g => new EventGroup(g.First().DisplaySource, g.ToList()))
            .OrderBy(g => g.IsAllIgnored)
            .ThenByDescending(g => g.HighestRuleSeverity ?? 0)
            .ThenBy(g => g.HighestLevel)
            .ThenByDescending(g => g.Count)
            .ThenBy(g => g.Source, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public IReadOnlyList<CategorySummary> BuildCategories(IReadOnlyList<TriageEvent> events)
    {
        var flagged = events.Where(e => e.Flag is not null).ToList();
        var list = new List<CategorySummary>();

        foreach (var category in Engine.RuleSet.Categories)
        {
            var inCategory = flagged.Where(e => string.Equals(e.Flag!.Category, category, StringComparison.OrdinalIgnoreCase)).ToList();
            var issues = inCategory
                .GroupBy(e => e.Flag!.Rule)
                .Select(g =>
                {
                    var rule = g.Key;
                    return new IssueSummary
                    {
                        Rule = rule,
                        Count = g.Count(),
                        LastSeen = g.Max(e => e.TimeCreated),
                        Escalated = rule.EscalateAtCount is int n && g.Count() >= n,
                        TopDetails = g.Where(e => !string.IsNullOrWhiteSpace(e.Flag!.Details))
                            .GroupBy(e => e.Flag!.Details!, StringComparer.OrdinalIgnoreCase)
                            .Select(d => (d.Key, d.Count()))
                            .OrderByDescending(d => d.Item2).ThenBy(d => d.Key, StringComparer.OrdinalIgnoreCase)
                            .ToList(),
                    };
                })
                .OrderByDescending(i => i.EffectiveSeverity)
                .ThenByDescending(i => i.Count)
                .ToList();

            RuleSeverity? highest = issues.Count > 0 ? issues.Max(i => i.EffectiveSeverity) : null;
            list.Add(new CategorySummary
            {
                Category = category,
                Count = inCategory.Count,
                LastSeen = inCategory.Count > 0 ? inCategory.Max(e => e.TimeCreated) : null,
                HighestSeverity = highest,
                Status = StatusFor(highest),
                Issues = issues,
            });
        }

        return list;
    }

    /// <summary>No hits is green, Low/Medium is amber, High/Critical (or an escalated rule) is red.</summary>
    public static StatusColor StatusFor(RuleSeverity? highest) => highest switch
    {
        null => StatusColor.Green,
        RuleSeverity.High or RuleSeverity.Critical => StatusColor.Red,
        _ => StatusColor.Amber,
    };

    /// <summary>
    /// e.g. "Top issues: Free space C: 3% free, Blue screen (BSOD) x2, Bad block on disk x14".
    /// Red health checks come first, then event issues by severity and count.
    /// </summary>
    public static string BuildTopIssuesLine(IReadOnlyList<CategorySummary> categories, IReadOnlyList<EventTriage.Core.Health.HealthCheck>? health = null, int max = 3,
        IReadOnlyList<Finding>? findings = null)
    {
        // A red finding ("Power loss at 18:20") says more than the raw event counts it was built from.
        var lead = (findings ?? []).Where(f => f.Severity == StatusColor.Red).Take(1).Select(f => f.Title);
        var redHealth = (health ?? []).Where(h => h.Status == StatusColor.Red).Select(h => h.Text);
        var top = lead.Concat(redHealth).Concat(categories
            .SelectMany(c => c.Issues)
            .OrderByDescending(i => i.EffectiveSeverity)
            .ThenByDescending(i => i.Count)
            .Select(i => $"{i.Title} x{i.Count}"))
            .Take(max)
            .ToList();

        return top.Count == 0
            ? "No known issues found."
            : "Top issues: " + string.Join(", ", top);
    }
}
