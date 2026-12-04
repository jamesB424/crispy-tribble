using EventTriage.Core.Models;

namespace EventTriage.Core.Rules;

/// <summary>Matches events against the known-culprit rules and the known-harmless (ignore) list.</summary>
public sealed class RuleEngine
{
    private readonly Index<TriageRule> _rules;
    private readonly Index<IgnoreRule> _ignore;

    public RuleEngine(RuleSet ruleSet)
    {
        RuleSet = ruleSet ?? throw new ArgumentNullException(nameof(ruleSet));
        _rules = new Index<TriageRule>(ruleSet.Rules);
        _ignore = new Index<IgnoreRule>(ruleSet.Ignore ?? []);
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
        var rule = _rules.FirstMatch(e);
        if (rule is null) return null;

        string? details = null;
        if (!string.IsNullOrWhiteSpace(rule.Details))
            details = DetailTemplate.Render(rule.Details, EventDataParser.Parse(e.Xml), e.Message);
        return new RuleMatch(rule, details);
    }

    /// <summary>The known-harmless entry that hides this event, or null.</summary>
    public IgnoreRule? MatchIgnore(TriageEvent e) => _ignore.FirstMatch(e);

    /// <summary>
    /// Sets <see cref="TriageEvent.Flag"/> and <see cref="TriageEvent.Ignored"/> on every event and returns
    /// how many were flagged. A culprit rule always beats an ignore entry.
    /// </summary>
    public int Apply(IEnumerable<TriageEvent> events)
    {
        var flagged = 0;
        foreach (var e in events)
        {
            e.Flag = Match(e);
            e.Ignored = e.Flag is null ? MatchIgnore(e) : null;
            if (e.Flag is not null) flagged++;
        }
        return flagged;
    }

    /// <summary>Event ID lookup plus the per-entry filters, shared by rules and ignore entries.</summary>
    private sealed class Index<T> where T : EventMatcher
    {
        private readonly Dictionary<int, List<(int Order, T Entry, HashSet<string> Sources)>> _byEventId = new();
        private readonly List<(int Order, T Entry, HashSet<string> Sources)> _anyId = [];

        public Index(IEnumerable<T> entries)
        {
            var order = 0;
            foreach (var entry in entries)
            {
                var sources = entry.AllSources.Select(SourceName.Normalize).Where(s => s.Length > 0).ToHashSet();
                if (entry.AnyEventId) _anyId.Add((order, entry, sources));
                foreach (var id in (entry.EventIds ?? []).Distinct())
                {
                    if (!_byEventId.TryGetValue(id, out var list)) _byEventId[id] = list = [];
                    list.Add((order, entry, sources));
                }
                order++;
            }
        }

        public T? FirstMatch(TriageEvent e)
        {
            _byEventId.TryGetValue(e.EventId, out var byId);
            if (byId is null && _anyId.Count == 0) return null;
            IEnumerable<(int Order, T Entry, HashSet<string> Sources)> candidates =
                _anyId.Count == 0 ? byId! : (byId ?? []).Concat(_anyId).OrderBy(c => c.Order); // keep file order

            var provider = SourceName.Normalize(e.ProviderName);
            var legacy = SourceName.Normalize(e.EventSourceName);

            foreach (var (_, entry, sources) in candidates)
            {
                if (!string.IsNullOrWhiteSpace(entry.Log) &&
                    !string.Equals(entry.Log, e.LogName, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!sources.Contains(provider) && (legacy.Length == 0 || !sources.Contains(legacy)))
                    continue;

                if (entry.Levels is { Count: > 0 } levels && !levels.Contains(e.Level))
                    continue;

                if (entry.MessageContains is { Count: > 0 } texts && !texts.Any(t => ContainsText(e, t)))
                    continue;

                if (entry.Data is { Count: > 0 } || entry.NotData is { Count: > 0 })
                {
                    var data = EventDataParser.Parse(e.Xml);
                    if (entry.Data is { Count: > 0 } required && !required.All(kv => DataMatches(data, kv.Key, kv.Value)))
                        continue;
                    if (entry.NotData is { Count: > 0 } excluded && excluded.Any(kv => DataMatches(data, kv.Key, kv.Value)))
                        continue;
                }

                return entry;
            }

            return null;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Text.RegularExpressions.Regex> Patterns = new();

        /// <summary>"BugcheckCode" looks up a named item, "#2" the third item by position. Missing never matches.</summary>
        internal static bool DataMatches(EventData data, string key, string pattern)
        {
            string? value;
            if (key.StartsWith('#') && int.TryParse(key.AsSpan(1), out var i))
                value = i >= 0 && i < data.Ordered.Count ? data.Ordered[i] : null;
            else
                value = data.Get(key);
            if (value is null) return false;
            var regex = Patterns.GetOrAdd(pattern, p => new System.Text.RegularExpressions.Regex(p,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(200)));
            return regex.IsMatch(TextCleanup.StripBidiMarks(value).Trim());
        }

        /// <summary>Checks the rendered message and the raw XML (the message DLL may be missing).</summary>
        private static bool ContainsText(TriageEvent e, string text) =>
            !string.IsNullOrEmpty(text) &&
            ((e.Message?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false) ||
             (e.Xml?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false));
    }
}
