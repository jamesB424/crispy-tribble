using EventTriage.Core.Models;

namespace EventTriage.Core.Analysis;

/// <summary>One-sentence, non-technical verdicts shared by the app window and the HTML report.</summary>
public static class PlainSummary
{
    /// <summary>"Needs attention", "A few things to fix" or "Looks healthy".</summary>
    public static string Headline(TriageResult r) => r.OverallStatus switch
    {
        StatusColor.Red => "Needs attention",
        StatusColor.Amber => "A few things to fix",
        _ => "Looks healthy",
    };

    /// <summary>A sentence under the headline that says how much there is to read.</summary>
    public static string Sentence(TriageResult r)
    {
        var findings = r.Findings.Count;
        var issues = OtherIssues(r).Count(i => !IsCoveredByFinding(r, i));
        var health = HealthToFix(r).Count;
        var parts = new List<string>();
        if (findings > 0) parts.Add(Plural(findings, "problem", "problems") + " with a suggested fix");
        if (health > 0) parts.Add(Plural(health, "health check", "health checks") + " to look at");
        if (issues > 0) parts.Add(Plural(issues, "other logged issue", "other logged issues"));
        var phrase = r.Window.FromPhrase;
        if (parts.Count == 0)
            return $"Nothing in the event logs {phrase} needs fixing.";
        return $"{char.ToUpperInvariant(phrase[0])}{phrase[1..]}: {Join(parts)}.";
    }

    /// <summary>
    /// Flagged issues, most severe first, with the ones a finding already explains last.
    /// "Other" because the findings above them cover the big ones.
    /// </summary>
    public static IReadOnlyList<IssueSummary> OtherIssues(TriageResult r) =>
        r.Categories.SelectMany(c => c.Issues)
            .OrderBy(i => IsCoveredByFinding(r, i))
            .ThenByDescending(i => i.EffectiveSeverity).ThenByDescending(i => i.Count)
            .ToList();

    /// <summary>
    /// True when a finding was drawn from this issue's latest event (findings carry the time of the event
    /// they're about), so the issue is already explained, with its fix, in the findings.
    /// </summary>
    public static bool IsCoveredByFinding(TriageResult r, IssueSummary i) =>
        r.Findings.Any(f => f.Time is DateTime t && Same(t, i.LastSeen) || f.EventTimes?.Any(t => Same(t, i.LastSeen)) == true);

    private static bool Same(DateTime a, DateTime b) => Math.Abs((a - b).TotalSeconds) < 1;

    /// <summary>True when a finding already explains this health check (the GPU hang behind a hard reset).</summary>
    public static bool IsCoveredByFinding(TriageResult r, EventTriage.Core.Health.HealthCheck h) =>
        r.Findings.Any(f => f.CoversHealth?.Contains(h.Name, StringComparer.OrdinalIgnoreCase) == true);

    /// <summary>Health checks that aren't fine and that no finding explains yet, worst first.</summary>
    public static IReadOnlyList<EventTriage.Core.Health.HealthCheck> HealthToFix(TriageResult r) =>
        r.Health.Where(h => h.Status is StatusColor.Red or StatusColor.Amber && !IsCoveredByFinding(r, h))
            .OrderByDescending(h => h.Status).ToList();

    private static string Plural(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";

    private static string Join(List<string> parts) =>
        parts.Count == 1 ? parts[0] : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1];
}
