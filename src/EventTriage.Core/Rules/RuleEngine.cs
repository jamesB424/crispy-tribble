using EventTriage.Core.Models;

namespace EventTriage.Core.Rules;

/// <summary>Matches events against the known-culprit rules.</summary>
public sealed class RuleEngine
{
    private readonly Dictionary<int, List<(TriageRule Rule, HashSet<string> Sources)>> _byEventId = new();

    public RuleEngine(RuleSet ruleSet)
    {
        RuleSet = ruleSet ?? throw new ArgumentNullException(nameof(ruleSet));
        foreach (var rule in ruleSet.Rules)
        {
            var sources = rule.AllSources.Select(SourceName.Normalize).Where(s => s.Length > 0).ToHashSet();
            foreach (var id in rule.EventIds.Distinct())
            {
                if (!_byEventId.TryGetValue(id, out var list)) _byEventId[id] = list = [];
                list.Add((rule, sources));
            }
        }
    }

    public RuleSet RuleSet { get; }

    /// <summary>Event IDs that rules target in the given log, used to build the Security XPath query.</summary>
    public IReadOnlyList<int> EventIdsForLog(string logName) =>
        RuleSet.Rules
            .Where(r => string.Equals(r.Log, logName, StringComparison.OrdinalIgnoreCase))
            .SelectMany(r => r.EventIds)
            .Distinct()
            .Order()
            .ToList();

    /// <summary>Returns the first matching rule (in file order), or null.</summary>
    public RuleMatch? Match(TriageEvent e)
    {
        if (!_byEventId.TryGetValue(e.EventId, out var candidates)) return null;

        var provider = SourceName.Normalize(e.ProviderName);
        var legacy = SourceName.Normalize(e.EventSourceName);

        foreach (var (rule, sources) in candidates)
        {
            if (!string.IsNullOrWhiteSpace(rule.Log) &&
                !string.Equals(rule.Log, e.LogName, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!sources.Contains(provider) && (legacy.Length == 0 || !sources.Contains(legacy)))
                continue;

            if (rule.Levels is { Count: > 0 } levels && !levels.Contains(e.Level))
                continue;

            string? details = null;
            if (!string.IsNullOrWhiteSpace(rule.Details))
                details = DetailTemplate.Render(rule.Details, EventDataParser.Parse(e.Xml));

            return new RuleMatch(rule, details);
        }

        return null;
    }

    /// <summary>Sets <see cref="TriageEvent.Flag"/> on every event and returns how many were flagged.</summary>
    public int Apply(IEnumerable<TriageEvent> events)
    {
        var flagged = 0;
        foreach (var e in events)
        {
            e.Flag = Match(e);
            if (e.Flag is not null) flagged++;
        }
        return flagged;
    }
}
