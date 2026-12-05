using System.Text;
using EventTriage.Core.Analysis;
using EventTriage.Core.Models;

namespace EventTriage.Core.Export;

/// <summary>How "Copy for ticket" lays out the summary.</summary>
public enum TicketFormat
{
    /// <summary>The full plain-text summary (fixed-width friendly).</summary>
    Plain,

    /// <summary>Headings and bullet lists for PSAs and chat tools that render Markdown (Halo, Teams, GitHub...).</summary>
    Markdown,

    /// <summary>A few lines: computer, verdict and the problems. For a ticket note or a text message.</summary>
    Short,
}

public static class TicketFormats
{
    public static string Label(TicketFormat f) => f switch
    {
        TicketFormat.Markdown => "Markdown",
        TicketFormat.Short => "Short",
        _ => "Plain text",
    };

    public static string Build(TriageResult result, TicketFormat format, EventTriage.Core.Baselines.BaselineComparison? comparison = null) => format switch
    {
        TicketFormat.Markdown => Markdown(result, comparison),
        TicketFormat.Short => Short(result),
        _ => TicketSummaryBuilder.Build(result, comparison: comparison),
    };

    /// <summary>"PC01: Needs attention (last 24 hours)" and one bullet per problem.</summary>
    public static string Short(TriageResult r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{r.Machine.ComputerName}: {PlainSummary.Headline(r)} ({r.Window.InlineLabel}, {TicketSummaryBuilder.StatusWord(r.OverallStatus)})");
        var lines = r.Findings.Select(f => f.Title)
            .Concat(r.Health.Where(h => h.Status is StatusColor.Red or StatusColor.Amber).Select(h => h.Text))
            .Concat(PlainSummary.OtherIssues(r).Where(i => !r.Findings.Any()).Take(5).Select(i => $"{i.Title} x{i.Count}"))
            .Distinct()
            .ToList();
        if (lines.Count == 0) sb.AppendLine("- Nothing needs fixing.");
        foreach (var l in lines.Take(8)) sb.AppendLine("- " + l);
        if (lines.Count > 8) sb.AppendLine($"- ...and {lines.Count - 8} more");
        return sb.ToString();
    }

    public static string Markdown(TriageResult r, EventTriage.Core.Baselines.BaselineComparison? comparison = null)
    {
        static string E(string? s) => (s ?? "").Replace("|", "\\|").Replace("*", "\\*").Replace("_", "\\_");
        var m = r.Machine;
        var sb = new StringBuilder();
        sb.AppendLine($"### EventTriage: {E(m.ComputerName)} - {TicketSummaryBuilder.StatusWord(r.OverallStatus)}");
        sb.AppendLine($"**{E(PlainSummary.Headline(r))}.** {E(PlainSummary.Sentence(r))}");
        sb.AppendLine();
        sb.AppendLine($"*{E(m.OsDescription)} (build {E(m.OsBuild)}), up {E(Format.Duration(m.Uptime))}. {E(r.Window.Label)}, scanned {E(Format.Timestamp(r.CollectedAt))}.*");

        if (r.Findings.Count > 0)
        {
            sb.AppendLine().AppendLine("**Findings**");
            foreach (var f in r.Findings)
            {
                sb.Append($"- **[{TicketSummaryBuilder.StatusWord(f.Severity).ToUpperInvariant()}] {E(f.Title)}**");
                if (!string.IsNullOrWhiteSpace(f.Detail)) sb.Append($" {E(f.Detail)}");
                if (!string.IsNullOrWhiteSpace(f.Fix)) sb.Append($" *Fix:* {E(f.Fix)}");
                sb.AppendLine();
            }
        }

        var bad = r.Health.Where(h => h.Status is StatusColor.Red or StatusColor.Amber).ToList();
        if (r.Health.Count > 0)
        {
            sb.AppendLine().AppendLine("**Health**");
            foreach (var h in bad)
                sb.AppendLine($"- **[{h.StatusWord.ToUpperInvariant()}] {E(h.Text)}**" + (string.IsNullOrWhiteSpace(h.Fix) ? "" : $" *Fix:* {E(h.Fix)}"));
            var fine = r.Health.Where(h => h.Status == StatusColor.Green).Select(h => h.Name.TrimEnd(':')).ToList();
            if (fine.Count > 0) sb.AppendLine($"- Fine: {E(string.Join(", ", fine))}");
        }

        if (comparison is not null)
        {
            sb.AppendLine().AppendLine("**Since baseline**");
            foreach (var line in comparison.SummaryLines()) sb.AppendLine("- " + E(line.Trim()));
        }

        var hits = r.Categories.Where(c => c.Count > 0).OrderByDescending(c => c.Status).ThenByDescending(c => c.Count).ToList();
        if (hits.Count > 0)
        {
            sb.AppendLine().AppendLine("**Flagged issues**");
            foreach (var c in hits)
                sb.AppendLine($"- **{E(c.Category)}** ({c.Count}): " + string.Join(", ", c.Issues.Select(i => $"{E(i.Title)} x{i.Count}")));
        }

        if (r.Timeline.Count > 0)
        {
            sb.AppendLine().AppendLine("**Timeline** (newest first)");
            foreach (var t in r.Timeline.Take(10))
                sb.AppendLine($"- `{Format.Timestamp(t.Time)}` {E(t.Kind)}: {E(t.Text)}" + (t.Count > 1 ? $" ({t.CountText})" : ""));
        }
        return sb.ToString();
    }
}
