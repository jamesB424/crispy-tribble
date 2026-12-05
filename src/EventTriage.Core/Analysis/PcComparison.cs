using EventTriage.Core.Export;
using EventTriage.Core.Models;

namespace EventTriage.Core.Analysis;

/// <summary>One line of a side-by-side comparison of two computers.</summary>
public sealed record CompareRow(string Section, string Item, string Left, StatusColor? LeftStatus, string Right, StatusColor? RightStatus)
{
    /// <summary>The two sides differ in colour, or in what they say.</summary>
    public bool Differs => LeftStatus != RightStatus || !string.Equals(Left, Right, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// "Why does this PC crash and that one doesn't?" Lines up two scans: overall status, Windows build, each
/// problem, each health check and each event area, differences first within each section.
/// </summary>
public sealed class PcComparison
{
    public const string Overall = "Overall", Problems = "Problems", Health = "Health checks", Areas = "Event areas";

    public PcComparison(TriageResult left, TriageResult right)
    {
        LeftResult = left;
        RightResult = right;
        Rows = Build(left, right);
    }

    public TriageResult LeftResult { get; }
    public TriageResult RightResult { get; }
    public string LeftName => LeftResult.Machine.ComputerName;
    public string RightName => RightResult.Machine.ComputerName;
    public IReadOnlyList<CompareRow> Rows { get; }

    public int DifferenceCount => Rows.Count(r => r.Differs && r.Section != Overall);

    /// <summary>"3 differences. Only PC01 has: Blue screen..., Disk errors".</summary>
    public string Headline
    {
        get
        {
            var onlyLeft = Rows.Where(r => r.Section == Problems && r.Right == "-").Select(r => r.Item).ToList();
            var onlyRight = Rows.Where(r => r.Section == Problems && r.Left == "-").Select(r => r.Item).ToList();
            var parts = new List<string> { DifferenceCount switch { 0 => "No differences found", 1 => "1 difference", var n => $"{n} differences" } };
            if (onlyLeft.Count > 0) parts.Add($"only {LeftName} has: {string.Join(", ", onlyLeft.Take(3))}{(onlyLeft.Count > 3 ? "..." : "")}");
            if (onlyRight.Count > 0) parts.Add($"only {RightName} has: {string.Join(", ", onlyRight.Take(3))}{(onlyRight.Count > 3 ? "..." : "")}");
            return string.Join("; ", parts) + ".";
        }
    }

    private static IReadOnlyList<CompareRow> Build(TriageResult a, TriageResult b)
    {
        var rows = new List<CompareRow>
        {
            new(Overall, "Status", TicketSummaryBuilder.StatusWord(a.OverallStatus), a.OverallStatus, TicketSummaryBuilder.StatusWord(b.OverallStatus), b.OverallStatus),
            new(Overall, "Windows", a.Machine.OsDescription + " (" + a.Machine.OsBuild + ")", null, b.Machine.OsDescription + " (" + b.Machine.OsBuild + ")", null),
            new(Overall, "Uptime", Format.Duration(a.Machine.Uptime), null, Format.Duration(b.Machine.Uptime), null),
            new(Overall, "Events", $"{a.Events.Count} ({a.FlaggedCount} flagged)", null, $"{b.Events.Count} ({b.FlaggedCount} flagged)", null),
        };

        // Problems: findings matched by title.
        var fa = a.Findings.GroupBy(f => f.Title, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var fb = b.Findings.GroupBy(f => f.Title, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        rows.AddRange(fa.Keys.Union(fb.Keys, StringComparer.OrdinalIgnoreCase)
            .Select(t => new CompareRow(Problems, t,
                fa.ContainsKey(t) ? "Yes" : "-", fa.TryGetValue(t, out var x) ? x.Severity : null,
                fb.ContainsKey(t) ? "Yes" : "-", fb.TryGetValue(t, out var y) ? y.Severity : null))
            .OrderByDescending(r => r.Differs).ThenByDescending(r => Max(r.LeftStatus, r.RightStatus)).ThenBy(r => r.Item, StringComparer.OrdinalIgnoreCase));

        // Health checks by name. A saved log has none (they'd describe this PC), so don't list every check as a difference.
        if (a.Health.Count == 0 || b.Health.Count == 0)
        {
            string Checked(TriageResult r) => r.Health.Count == 0
                ? r.Machine.IsFromFile ? "Not checked (saved log)" : "Not checked"
                : $"{r.Health.Count(h => h.Status is StatusColor.Red or StatusColor.Amber)} of {r.Health.Count} need attention";
            rows.Add(new CompareRow(Overall, "Health checks", Checked(a), null, Checked(b), null));
        }
        else
        {
        var ha = a.Health.GroupBy(h => h.Name).ToDictionary(g => g.Key, g => g.First());
        var hb = b.Health.GroupBy(h => h.Name).ToDictionary(g => g.Key, g => g.First());
        rows.AddRange(ha.Keys.Union(hb.Keys)
            .Select(n => new CompareRow(Health, n.TrimEnd(':'),
                ha.TryGetValue(n, out var x) ? x.Value : "-", x?.Status,
                hb.TryGetValue(n, out var y) ? y.Value : "-", y?.Status))
            .OrderByDescending(r => r.LeftStatus != r.RightStatus).ThenByDescending(r => Max(r.LeftStatus, r.RightStatus)).ThenBy(r => r.Item, StringComparer.OrdinalIgnoreCase));
        }

        // Event areas by category, counts side by side.
        var ca = a.Categories.Where(c => c.Count > 0).ToDictionary(c => c.Category);
        var cb = b.Categories.Where(c => c.Count > 0).ToDictionary(c => c.Category);
        rows.AddRange(ca.Keys.Union(cb.Keys)
            .Select(c => new CompareRow(Areas, c,
                ca.TryGetValue(c, out var x) ? x.Count.ToString() : "0", x?.Status,
                cb.TryGetValue(c, out var y) ? y.Count.ToString() : "0", y?.Status))
            .OrderByDescending(r => r.LeftStatus != r.RightStatus).ThenByDescending(r => Max(r.LeftStatus, r.RightStatus)).ThenBy(r => r.Item, StringComparer.OrdinalIgnoreCase));

        return rows;
    }

    private static StatusColor? Max(StatusColor? a, StatusColor? b) => a is null ? b : b is null ? a : (a > b ? a : b);

    /// <summary>Plain text for a ticket: one line per difference.</summary>
    public string ToText()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"EventTriage comparison: {LeftName} vs {RightName}");
        sb.AppendLine(Headline);
        foreach (var section in Rows.GroupBy(r => r.Section))
        {
            var diffs = section.Where(r => r.Differs || section.Key == Overall).ToList();
            if (diffs.Count == 0) continue;
            sb.AppendLine().AppendLine(section.Key + ":");
            foreach (var r in diffs) sb.AppendLine($"  {r.Item}: {LeftName} {r.Left} | {RightName} {r.Right}");
        }
        return sb.ToString();
    }
}
