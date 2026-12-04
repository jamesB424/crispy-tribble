using System.Net;
using System.Text;
using EventTriage.Core.Analysis;
using EventTriage.Core.Models;

namespace EventTriage.Core.Export;

/// <summary>Standalone single-file HTML report (inline CSS, no scripts, no external resources).</summary>
public static class HtmlReportBuilder
{
    public static string Build(TriageResult result, int maxEventsPerGroup = 200)
    {
        static string H(string? s) => WebUtility.HtmlEncode(s ?? "");
        var m = result.Machine;
        var sb = new StringBuilder();

        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"en\"><head><meta charset=\"utf-8\">");
        sb.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        sb.AppendLine($"<title>EventTriage report - {H(m.ComputerName)}</title>");
        sb.AppendLine("<style>");
        sb.AppendLine(Stylesheet);
        sb.AppendLine("</style></head><body>");

        sb.AppendLine($"<h1>EventTriage report: {H(m.ComputerName)}</h1>");
        sb.AppendLine("<table class=\"facts\">");
        Fact(sb, "OS", $"{m.OsDescription} (build {m.OsBuild})");
        Fact(sb, "Uptime", Format.Duration(m.Uptime) + (m.LastBoot is DateTime b ? $" (last boot {Format.Timestamp(b)})" : ""));
        Fact(sb, "Time window", $"{result.Window.Label}, collected {Format.Timestamp(result.CollectedAt)}");
        Fact(sb, "Events", $"{result.Events.Count} total, {result.FlaggedCount} flagged");
        if (result.IgnoredEvents.Count > 0)
            Fact(sb, "Hidden as harmless", $"{result.IgnoredEvents.Count} ({result.IgnoredSummary()})");
        foreach (var s in result.LogStatuses.Where(s => s.Outcome != LogOutcome.Success))
            Fact(sb, $"{s.LogName} log", TicketSummaryBuilder.Describe(s));
        sb.AppendLine("</table>");

        sb.AppendLine($"<p class=\"top {Css(result.OverallStatus)}\">{H(result.TopIssuesLine)}</p>");

        if (result.Findings.Count > 0)
        {
            sb.AppendLine("<h2>Findings</h2>");
            sb.AppendLine("<table class=\"grid\"><thead><tr><th>Status</th><th>Finding</th><th>Details</th><th>Suggested fix</th></tr></thead><tbody>");
            foreach (var f in result.Findings)
                sb.AppendLine($"<tr><td><span class=\"badge {Css(f.Severity)}\">{H(f.Severity.ToString())}</span></td><td>{H(f.Title)}</td><td>{H(f.Detail)}</td><td>{H(f.Fix)}</td></tr>");
            sb.AppendLine("</tbody></table>");
        }

        if (result.Health.Count > 0)
        {
            sb.AppendLine("<h2>Health</h2>");
            sb.AppendLine("<table class=\"grid\"><thead><tr><th>Check</th><th>Status</th><th>Result</th><th>Details</th><th>Suggested fix</th></tr></thead><tbody>");
            foreach (var h in result.Health)
            {
                var css = h.Status is StatusColor st ? Css(st) : "";
                sb.AppendLine($"<tr><td>{H(h.Name)}</td><td><span class=\"badge {css}\">{H(h.StatusWord)}</span></td><td>{H(h.Value)}</td><td>{H(h.Detail)}</td><td>{H(h.Fix)}</td></tr>");
            }
            sb.AppendLine("</tbody></table>");
        }

        if (result.Crashes is { } crashes)
        {
            if (crashes.Dumps.Count > 0)
            {
                sb.AppendLine("<h2>Crash dumps</h2>");
                sb.AppendLine("<table class=\"grid\"><thead><tr><th>Time</th><th>Stop code</th><th>Meaning</th><th>Parameters</th><th>File</th></tr></thead><tbody>");
                foreach (var d in crashes.Dumps.OrderByDescending(d => d.Time))
                    sb.AppendLine($"<tr><td>{H(Format.Timestamp(d.Time))}</td><td>{H(d.StopText)}</td><td>{H(d.Stop.Meaning)}</td><td>{H(d.ParameterText)}</td><td>{H(d.Path)}</td></tr>");
                sb.AppendLine("</tbody></table>");
            }
            if (crashes.Changes.Count > 0)
            {
                sb.AppendLine("<h2>Software changes in window</h2>");
                sb.AppendLine("<table class=\"grid\"><thead><tr><th>Time</th><th>Product</th><th>What happened</th></tr></thead><tbody>");
                foreach (var c in crashes.NotableChanges.OrderByDescending(c => c.Time))
                    sb.AppendLine($"<tr><td>{H(Format.Timestamp(c.Time))}</td><td>{H(c.Product)}</td><td>{H(c.Message)}</td></tr>");
                sb.AppendLine("</tbody></table>");
                if (crashes.StoreAppChangeCount > 0)
                    sb.AppendLine($"<p class=\"muted\">{crashes.StoreAppChangeCount} Microsoft Store app update(s) not shown.</p>");
            }
        }

        if (result.Gpu is { } gpu && (gpu.Adapters.Count > 0 || gpu.LiveDumps.Count > 0 || gpu.VendorLogs.Count > 0))
        {
            sb.AppendLine("<h2>Graphics</h2>");
            if (gpu.Adapters.Count > 0)
                sb.AppendLine("<p>" + string.Join("<br>", gpu.Adapters.Select(a => H(a.Text))) + "</p>");
            if (gpu.LiveDumps.Count > 0)
            {
                sb.AppendLine("<table class=\"grid\"><thead><tr><th>Time</th><th>Live dump</th><th>Meaning</th><th>File</th></tr></thead><tbody>");
                foreach (var d in gpu.LiveDumps.OrderByDescending(d => d.Dump.Time))
                    sb.AppendLine($"<tr><td>{H(Format.Timestamp(d.Dump.Time))}</td><td>{H(d.Dump.StopText)}</td><td>{H(d.Dump.Stop.Meaning)}</td><td>{H(d.Dump.Path)}</td></tr>");
                sb.AppendLine("</tbody></table>");
            }
            if (gpu.VendorLogs.Count > 0)
            {
                sb.AppendLine("<table class=\"grid\"><thead><tr><th>Vendor file</th><th>Last written</th><th>Error lines</th><th>Most recent errors</th></tr></thead><tbody>");
                foreach (var f in gpu.VendorLogs)
                    sb.AppendLine($"<tr><td>{H(f.Path)}</td><td>{H(Format.Timestamp(f.LastWrite))}</td><td>{(f.IsDump ? "crash dump" : f.ErrorCount.ToString())}</td><td>{string.Join("<br>", f.Samples.TakeLast(4).Select(l => H(l.Text)))}</td></tr>");
                sb.AppendLine("</tbody></table>");
            }
        }

        if (result.Timeline.Count > 0)
        {
            sb.AppendLine("<h2>Timeline</h2>");
            sb.AppendLine("<table class=\"grid\"><thead><tr><th>Time</th><th>What</th><th>Details</th><th>Repeats</th></tr></thead><tbody>");
            foreach (var t in result.Timeline)
            {
                var badge = t.Status is StatusColor st ? $"<span class=\"badge {Css(st)}\">{H(t.Kind)}</span>" : H(t.Kind);
                sb.AppendLine($"<tr><td class=\"nowrap\">{H(Format.Timestamp(t.Time))}</td><td class=\"nowrap\">{badge}</td><td>{H(t.Text)}</td><td class=\"nowrap\">{H(t.CountText)}</td></tr>");
            }
            sb.AppendLine("</tbody></table>");
        }

        if (result.AppCrashes.Count > 0)
        {
            sb.AppendLine("<h2>App crashes and hangs</h2>");
            sb.AppendLine("<table class=\"grid\"><thead><tr><th>Program</th><th>Crashes</th><th>Hangs</th><th>Last</th><th>Faulting modules</th><th>Exceptions</th><th>Suggested fix</th></tr></thead><tbody>");
            foreach (var g in result.AppCrashes)
                sb.AppendLine($"<tr><td>{H(g.App)}</td><td>{g.Crashes}</td><td>{g.Hangs}</td><td class=\"nowrap\">{H(Format.Timestamp(g.Last))}</td>" +
                              $"<td>{string.Join("<br>", g.Modules.Take(4).Select(mo => $"{H(mo.Name)} x{mo.Count} <span class=\"small\">{H(mo.Kind)}</span>"))}</td>" +
                              $"<td>{string.Join("<br>", g.Exceptions.Take(3).Select(H))}</td><td>{H(AppCrashAnalyzer.Fix(g))}</td></tr>");
            sb.AppendLine("</tbody></table>");
        }

        sb.AppendLine("<h2>Summary</h2><div class=\"tiles\">");
        foreach (var c in result.Categories)
        {
            sb.AppendLine($"<div class=\"tile {Css(c.Status)}\"><div class=\"cat\">{H(c.Category)}</div>" +
                          $"<div class=\"count\">{c.Count}</div><div class=\"seen\">{(c.LastSeen is null ? "None" : "Last " + H(Format.Timestamp(c.LastSeen)))}</div></div>");
        }
        sb.AppendLine("</div>");

        var flaggedCats = result.Categories.Where(c => c.Count > 0).ToList();
        if (flaggedCats.Count > 0)
        {
            sb.AppendLine("<h2>Flagged issues</h2>");
            sb.AppendLine("<table class=\"grid\"><thead><tr><th>Category</th><th>Issue</th><th>Count</th><th>Last seen</th><th>What it means</th><th>Suggested fix</th><th>Details</th></tr></thead><tbody>");
            foreach (var c in flaggedCats)
            foreach (var i in c.Issues)
            {
                var details = string.Join("<br>", i.TopDetails.Take(5).Select(d => H(d.Detail) + (d.Count > 1 ? $" ({d.Count}x)" : "")));
                sb.AppendLine($"<tr><td><span class=\"badge {Css(TriageAnalyzer.StatusFor(i.EffectiveSeverity))}\">{H(c.Category)}</span></td>" +
                              $"<td>{H(i.Title)}</td><td>{i.Count}</td><td>{H(Format.Timestamp(i.LastSeen))}</td><td>{H(i.Rule.Explanation)}</td><td>{H(i.Rule.Fix)}</td><td>{details}</td></tr>");
            }
            sb.AppendLine("</tbody></table>");
        }

        sb.AppendLine("<h2>Events by source</h2>");
        foreach (var g in result.Groups)
        {
            sb.AppendLine($"<details{(g.IsFlagged ? " open" : "")}><summary><b>{H(g.Source)}</b> &middot; {g.Count} event(s) &middot; " +
                          $"highest {H(g.HighestLevel.ToDisplay())} &middot; last {H(Format.Timestamp(g.LastSeen))}" +
                          string.Concat(g.Categories.Select(c => $" <span class=\"badge flag\">{H(c)}</span>")) + "</summary>");
            sb.AppendLine("<table class=\"grid\"><thead><tr><th>Time</th><th>Log</th><th>ID</th><th>Level</th><th>Flag</th><th>Message</th></tr></thead><tbody>");
            foreach (var e in g.Events.Take(maxEventsPerGroup))
            {
                var flag = e.Flag is null ? "" : $"<span class=\"badge flag\">{H(e.Flag.Title)}</span>" + (e.Flag.Details is null ? "" : $"<div class=\"small\">{H(e.Flag.Details)}</div>");
                sb.AppendLine($"<tr><td class=\"nowrap\">{H(Format.Timestamp(e.TimeCreated))}</td><td>{H(e.LogName)}</td><td>{e.EventId}</td>" +
                              $"<td>{H(e.Level.ToDisplay())}</td><td>{flag}</td><td><pre>{H(e.Message)}</pre></td></tr>");
            }
            if (g.Count > maxEventsPerGroup)
                sb.AppendLine($"<tr><td colspan=\"6\">...{g.Count - maxEventsPerGroup} more event(s) not shown. Export to CSV for the full list.</td></tr>");
            sb.AppendLine("</tbody></table></details>");
        }

        sb.AppendLine($"<footer>Generated by EventTriage on {H(Format.Timestamp(result.CollectedAt))}.</footer>");
        sb.AppendLine("</body></html>");
        return sb.ToString();
    }

    public static void Write(TriageResult result, string path) =>
        File.WriteAllText(path, Build(result), new UTF8Encoding(false));

    private static void Fact(StringBuilder sb, string label, string value) =>
        sb.AppendLine($"<tr><th>{WebUtility.HtmlEncode(label)}</th><td>{WebUtility.HtmlEncode(value)}</td></tr>");

    private static string Css(StatusColor s) => s switch
    {
        StatusColor.Red => "red",
        StatusColor.Amber => "amber",
        _ => "green",
    };

    private const string Stylesheet = """
        :root { --red:#c62828; --amber:#ef8f00; --green:#2e7d32; --line:#d8dce3; --muted:#5f6670; }
        body { font-family: "Segoe UI", system-ui, sans-serif; margin: 24px; color:#1d2128; background:#fff; }
        h1 { font-size: 22px; margin: 0 0 12px; } h2 { font-size: 17px; margin: 24px 0 8px; }
        table.facts th { text-align:left; padding:2px 16px 2px 0; color:var(--muted); font-weight:600; }
        .muted { color:var(--muted); }
        .top { font-weight:600; padding:8px 12px; border-left:4px solid; background:#f6f7f9; }
        .top.red { border-color:var(--red);} .top.amber { border-color:var(--amber);} .top.green { border-color:var(--green);}
        .tiles { display:flex; flex-wrap:wrap; gap:10px; }
        .tile { border:1px solid var(--line); border-top:5px solid; border-radius:6px; padding:8px 12px; min-width:170px; }
        .tile.red { border-top-color:var(--red);} .tile.amber { border-top-color:var(--amber);} .tile.green { border-top-color:var(--green);}
        .tile .cat { font-size:13px; color:var(--muted);} .tile .count { font-size:24px; font-weight:700;} .tile .seen { font-size:12px; color:var(--muted);}
        table.grid { border-collapse:collapse; width:100%; font-size:13px; margin:6px 0 12px; }
        table.grid th, table.grid td { border:1px solid var(--line); padding:4px 6px; vertical-align:top; text-align:left; }
        table.grid th { background:#f0f2f5; }
        .badge { display:inline-block; padding:1px 7px; border-radius:10px; font-size:12px; color:#fff; background:var(--muted); }
        .badge.red { background:var(--red);} .badge.amber { background:var(--amber);} .badge.green { background:var(--green);} .badge.flag { background:#455a9c; }
        details { border:1px solid var(--line); border-radius:6px; padding:6px 10px; margin:6px 0; }
        summary { cursor:pointer; } pre { white-space:pre-wrap; margin:0; font-family: Consolas, monospace; font-size:12px; }
        .small { font-size:12px; color:var(--muted);} .nowrap { white-space:nowrap; }
        footer { margin-top:24px; font-size:12px; color:var(--muted); }
        """;
}
