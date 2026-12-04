using EventTriage.Core.Analysis;
using EventTriage.Core.Export;
using EventTriage.Core.Models;

namespace EventTriage.Core.Baselines;

/// <summary>
/// What changed since a baseline: events that happened after it was saved (so a fix that didn't hold shows up),
/// which of those are new kinds of problem, and which flagged issues haven't recurred.
/// </summary>
public sealed class BaselineComparison
{
    private readonly HashSet<string> _known;

    public BaselineComparison(Baseline baseline, TriageResult current)
    {
        Baseline = baseline;
        _known = baseline.Entries.Keys.ToHashSet();

        SinceBaseline = current.Events.Where(e => e.TimeCreated > baseline.SavedAt).ToList();
        NewKinds = SinceBaseline.Where(e => !_known.Contains(Baseline.SignatureOf(e)))
            .GroupBy(Baseline.SignatureOf)
            .Select(g => (Label: Baseline.LabelOf(g.First()), Count: g.Count(), Flagged: g.First().Flag is not null))
            .OrderByDescending(x => x.Flagged).ThenByDescending(x => x.Count)
            .ToList();
        Recurring = SinceBaseline.Where(e => e.Flag is not null && _known.Contains(Baseline.SignatureOf(e)))
            .GroupBy(Baseline.SignatureOf)
            .Select(g => (Label: Baseline.LabelOf(g.First()), Count: g.Count()))
            .OrderByDescending(x => x.Count)
            .ToList();

        var recurringKeys = SinceBaseline.Select(Baseline.SignatureOf).ToHashSet();
        NotSeenSince = baseline.Entries
            .Where(kv => kv.Value.Flagged && !recurringKeys.Contains(kv.Key))
            .Select(kv => kv.Value.Label)
            .OrderBy(l => l, StringComparer.OrdinalIgnoreCase)
            .ToList();

        HealthChanges = current.Health
            .Where(h => baseline.Health.TryGetValue(h.Name, out var before) && before != h.StatusWord)
            .Select(h => $"{h.Name}: {baseline.Health[h.Name]} → {h.StatusWord}")
            .ToList();
    }

    public Baseline Baseline { get; }

    /// <summary>Events newer than the baseline.</summary>
    public IReadOnlyList<TriageEvent> SinceBaseline { get; }

    /// <summary>Kinds of event/issue the baseline never saw.</summary>
    public IReadOnlyList<(string Label, int Count, bool Flagged)> NewKinds { get; }

    /// <summary>Flagged issues from the baseline that happened again afterwards (the fix didn't hold).</summary>
    public IReadOnlyList<(string Label, int Count)> Recurring { get; }

    /// <summary>Flagged issues from the baseline with no occurrence since.</summary>
    public IReadOnlyList<string> NotSeenSince { get; }

    public IReadOnlyList<string> HealthChanges { get; }

    public bool IsNew(TriageEvent e) => e.TimeCreated > Baseline.SavedAt;

    public bool IsNewKind(TriageEvent e) => IsNew(e) && !_known.Contains(Baseline.SignatureOf(e));

    /// <summary>One line for the banner: "Since baseline 2026-12-03 20:00: 5 events, 1 new kind, 2 recurring, 3 not seen since."</summary>
    public string Headline =>
        $"Since baseline {Format.Timestamp(Baseline.SavedAt)}: {SinceBaseline.Count} event(s), " +
        $"{NewKinds.Count} new kind(s), {Recurring.Count} recurring issue(s), {NotSeenSince.Count} issue(s) not seen since.";

    /// <summary>Lines for the ticket summary.</summary>
    public IEnumerable<string> SummaryLines(int max = 5)
    {
        yield return Headline;
        foreach (var (label, count) in Recurring.Take(max))
            yield return $"  Recurring: {label}" + (count > 1 ? $" ({count}x)" : "");
        foreach (var (label, count, _) in NewKinds.Take(max))
            yield return $"  New: {label}" + (count > 1 ? $" ({count}x)" : "");
        foreach (var label in NotSeenSince.Take(max))
            yield return $"  Not seen since: {label}";
        foreach (var change in HealthChanges)
            yield return $"  Health: {change}";
    }
}
