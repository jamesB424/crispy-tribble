using System.Net;
using System.Text;
using EventTriage.Core.Analysis;
using EventTriage.Core.Models;

namespace EventTriage.Core.Export;

/// <summary>Standalone single-file HTML report (inline CSS, no scripts, no external resources).</summary>
public static class HtmlReportBuilder
{
    public static string Build(TriageResult result, int maxEventsPerGroup = 200, ReportBranding? branding = null)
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
        if (branding is { IsEmpty: false }) sb.AppendLine(ReportBranding.Css);
        sb.AppendLine("</style></head><body>");
        if (branding is { IsEmpty: false }) sb.AppendLine(branding.HtmlHeader());

        var status = Css(result.OverallStatus);
        sb.AppendLine($"<h1>{H(m.ComputerName)}</h1>");
        sb.AppendLine($"<p class=\"muted\">{H(m.OsDescription)} (build {H(m.OsBuild)}) &middot; up {H(Format.Duration(m.Uptime))} &middot; " +
                      $"{H(result.Window.Label)}, scanned {H(Format.Timestamp(result.CollectedAt))}</p>");
        sb.AppendLine($"<div class=\"verdict {status}\"><div class=\"headline\">{H(PlainSummary.Headline(result))}</div><div>{H(PlainSummary.Sentence(result))}</div></div>");
        foreach (var s in result.LogStatuses.Where(s => s.Outcome != LogOutcome.Success))
            sb.AppendLine($"<p class=\"warn\">{H(s.LogName)} log: {H(TicketSummaryBuilder.Describe(s))}</p>");

        // 1. The conclusions, each with what to do. This is the part most people need.
        if (result.Findings.Count > 0)
        {
            sb.AppendLine("<h2>What's wrong and what to do</h2>");
            foreach (var f in result.Findings)
            {
                sb.AppendLine($"<div class=\"card {Css(f.Severity)}\"><div class=\"title\">{H(f.Title)}</div>");
                if (!string.IsNullOrWhiteSpace(f.Detail)) sb.AppendLine($"<p>{H(f.Detail)}</p>");
                if (!string.IsNullOrWhiteSpace(f.Fix)) sb.AppendLine($"<p class=\"fix\"><b>What to do:</b> {H(f.Fix)}</p>");
                sb.AppendLine("</div>");
            }
        }

        // 2. Health: only what isn't fine, with the fine ones in one line.
        if (result.Health.Count > 0)
        {
            var bad = PlainSummary.HealthToFix(result);
            var explained = result.Health.Where(h => h.Status is StatusColor.Red or StatusColor.Amber && PlainSummary.IsCoveredByFinding(result, h)).Select(h => h.Name).ToList();
            var good = result.Health.Where(h => h.Status is StatusColor.Green).Select(h => h.Name).ToList();
            sb.AppendLine("<h2>Health</h2>");
            foreach (var h in bad)
            {
                sb.AppendLine($"<div class=\"card {Css(h.Status!.Value)}\"><div class=\"title\">{H(h.Name)}: {H(h.Value)}</div>");
                if (!string.IsNullOrWhiteSpace(h.Detail)) sb.AppendLine($"<p>{H(h.Detail)}</p>");
                if (!string.IsNullOrWhiteSpace(h.Fix)) sb.AppendLine($"<p class=\"fix\"><b>What to do:</b> {H(h.Fix)}</p>");
                sb.AppendLine("</div>");
            }
            if (explained.Count > 0)
                sb.AppendLine($"<p>Explained above: {H(string.Join(", ", explained))}.</p>");
            if (good.Count > 0)
                sb.AppendLine($"<p class=\"ok\">&#10003; Fine: {H(string.Join(", ", good))}.</p>");
            {
                sb.AppendLine("<details><summary>All health checks</summary>");
                sb.AppendLine("<table class=\"grid\"><tbody>");
                foreach (var h in result.Health)
                    sb.AppendLine($"<tr><td>{H(h.Name)}</td><td>{H(h.StatusWord)}</td><td>{H(h.Value)}</td><td>{H(h.Detail)}</td></tr>");
                sb.AppendLine("</tbody></table></details>");
            }
        }

        // 3. Everything else the rules flagged, one line each; the explanation and fix open on click.
        var issues = PlainSummary.OtherIssues(result);
        if (issues.Count > 0)
        {
            sb.AppendLine(result.Findings.Count > 0 ? "<h2>Other things in the logs</h2>" : "<h2>Things in the logs</h2>");
            sb.AppendLine("<p class=\"muted\">Click one to see what it means and what to do.</p>");
            foreach (var i in issues)
            {
                var example = PlainSummary.IsCoveredByFinding(result, i) ? "explained above" : i.TopDetails.FirstOrDefault().Detail;
                sb.AppendLine($"<details class=\"issue\"><summary><span class=\"dot {Css(TriageAnalyzer.StatusFor(i.EffectiveSeverity))}\"></span>" +
                              $"<b>{H(i.Title)}</b> <span class=\"muted\">&times;{i.Count}, last {H(Format.Timestamp(i.LastSeen))}" +
                              (string.IsNullOrWhiteSpace(example) ? "" : $" &middot; {H(example)}") + "</span></summary>");
                sb.AppendLine($"<p>{H(i.Rule.Explanation)}</p>");
                if (!string.IsNullOrWhiteSpace(i.Rule.Fix)) sb.AppendLine($"<p class=\"fix\"><b>What to do:</b> {H(i.Rule.Fix)}</p>");
                if (i.TopDetails.Count > 1)
                    sb.AppendLine("<ul>" + string.Concat(i.TopDetails.Take(5).Select(d => $"<li>{H(d.Detail)}{(d.Count > 1 ? $" ({d.Count}x)" : "")}</li>")) + "</ul>");
                sb.AppendLine("</details>");
            }
        }
        else if (result.Findings.Count == 0)
        {
            sb.AppendLine("<p>No problems were flagged in the event logs.</p>");
        }

        // 4. Raw detail for the technician, all collapsed.
        sb.AppendLine("<h2>More detail</h2>");

        if (result.Crashes is { } crashes)
        {
            if (crashes.Dumps.Count > 0)
            {
                Open(sb, "Crash dumps", crashes.Dumps.Count);
                sb.AppendLine("<table class=\"grid\"><thead><tr><th>Time</th><th>Stop code</th><th>Meaning</th><th>File</th></tr></thead><tbody>");
                foreach (var d in crashes.Dumps.OrderByDescending(d => d.Time))
                    sb.AppendLine($"<tr><td class=\"nowrap\">{H(Format.Timestamp(d.Time))}</td><td>{H(d.StopText)}<div class=\"small\">{H(d.ParameterText)}</div></td><td>{H(d.Stop.Meaning)}</td><td>{H(d.Path)}</td></tr>");
                sb.AppendLine("</tbody></table></details>");
            }
            if (crashes.Changes.Count > 0)
            {
                Open(sb, "Software changes", crashes.NotableChanges.Count);
                sb.AppendLine("<table class=\"grid\"><tbody>");
                foreach (var c in crashes.NotableChanges.OrderByDescending(c => c.Time))
                    sb.AppendLine($"<tr><td class=\"nowrap\">{H(Format.Timestamp(c.Time))}</td><td>{H(c.Product)}</td><td>{H(c.Message)}</td></tr>");
                sb.AppendLine("</tbody></table>");
                if (crashes.StoreAppChangeCount > 0)
                    sb.AppendLine($"<p class=\"muted\">{crashes.StoreAppChangeCount} Microsoft Store app update(s) not shown.</p>");
                sb.AppendLine("</details>");
            }
        }

        if (result.Timeline.Count > 0)
        {
            Open(sb, "Timeline", result.Timeline.Count);
            sb.AppendLine("<table class=\"grid\"><tbody>");
            foreach (var t in result.Timeline)
            {
                var kind = t.Status is StatusColor st ? $"<span class=\"dot {Css(st)}\"></span>{H(t.Kind)}" : H(t.Kind);
                sb.AppendLine($"<tr><td class=\"nowrap\">{H(Format.Timestamp(t.Time))}</td><td class=\"nowrap\">{kind}</td><td>{H(t.Text)} <span class=\"muted\">{H(t.CountText)}</span></td></tr>");
            }
            sb.AppendLine("</tbody></table></details>");
        }

        if (result.AppCrashes.Count > 0)
        {
            Open(sb, "App crashes and hangs", result.AppCrashes.Count);
            sb.AppendLine("<table class=\"grid\"><thead><tr><th>Program</th><th>Crashes / hangs</th><th>Faulting modules</th><th>What to do</th></tr></thead><tbody>");
            foreach (var g in result.AppCrashes)
                sb.AppendLine($"<tr><td>{H(g.App)}<div class=\"small\">last {H(Format.Timestamp(g.Last))}</div></td><td>{g.Crashes} / {g.Hangs}</td>" +
                              $"<td>{string.Join("<br>", g.Modules.Take(4).Select(mo => $"{H(mo.Name)} x{mo.Count} <span class=\"small\">{H(mo.Kind)}</span>"))}" +
                              $"{string.Concat(g.Exceptions.Take(2).Select(x => $"<div class=\"small\">{H(x)}</div>"))}</td><td>{H(AppCrashAnalyzer.Fix(g))}</td></tr>");
            sb.AppendLine("</tbody></table></details>");
        }

        if (result.Gpu is { } gpu && (gpu.Adapters.Count > 0 || gpu.LiveDumps.Count > 0 || gpu.VendorLogs.Count > 0))
        {
            Open(sb, "Graphics", null);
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
                sb.AppendLine("<table class=\"grid\"><thead><tr><th>Vendor file</th><th>Error lines</th><th>Most recent errors</th></tr></thead><tbody>");
                foreach (var f in gpu.VendorLogs)
                    sb.AppendLine($"<tr><td>{H(f.Path)}<div class=\"small\">written {H(Format.Timestamp(f.LastWrite))}</div></td><td>{(f.IsDump ? "crash dump" : f.ErrorCount.ToString())}</td><td>{string.Join("<br>", f.Samples.TakeLast(4).Select(l => H(l.Text)))}</td></tr>");
                sb.AppendLine("</tbody></table>");
            }
            sb.AppendLine("</details>");
        }

        Open(sb, "All events by source", result.Events.Count);
        sb.AppendLine($"<p class=\"muted\">{result.Events.Count} event(s), {result.FlaggedCount} flagged." +
                      (result.IgnoredEvents.Count > 0 ? $" {result.IgnoredEvents.Count} known-harmless event(s) hidden ({H(result.IgnoredSummary())})." : "") + "</p>");
        foreach (var g in result.Groups)
        {
            sb.AppendLine($"<details class=\"inner\"><summary><b>{H(g.Source)}</b> &middot; {g.Count} event(s) &middot; " +
                          $"highest {H(g.HighestLevel.ToDisplay())} &middot; last {H(Format.Timestamp(g.LastSeen))}" +
                          string.Concat(g.Categories.Select(c => $" <span class=\"badge flag\">{H(c)}</span>")) + "</summary>");
            sb.AppendLine("<table class=\"grid\"><thead><tr><th>Time</th><th>ID</th><th>Level</th><th>Flag</th><th>Message</th></tr></thead><tbody>");
            foreach (var e in g.Events.Take(maxEventsPerGroup))
            {
                var flag = e.Flag is null ? "" : $"<span class=\"badge flag\">{H(e.Flag.Title)}</span>" + (e.Flag.Details is null ? "" : $"<div class=\"small\">{H(e.Flag.Details)}</div>");
                sb.AppendLine($"<tr><td class=\"nowrap\">{H(Format.Timestamp(e.TimeCreated))}<div class=\"small\">{H(e.LogName)}</div></td><td>{e.EventId}</td>" +
                              $"<td>{H(e.Level.ToDisplay())}</td><td>{flag}</td><td><pre>{H(e.Message)}</pre></td></tr>");
            }
            if (g.Count > maxEventsPerGroup)
                sb.AppendLine($"<tr><td colspan=\"5\">...{g.Count - maxEventsPerGroup} more event(s) not shown. Export to CSV for the full list.</td></tr>");
            sb.AppendLine("</tbody></table></details>");
        }
        sb.AppendLine("</details>");

        sb.AppendLine($"<footer>{branding?.FooterPrefix}Generated by EventTriage on {H(Format.Timestamp(result.CollectedAt))}.</footer>");
        sb.AppendLine("</body></html>");
        return sb.ToString();
    }

    public static void Write(TriageResult result, string path, ReportBranding? branding = null) =>
        File.WriteAllText(path, Build(result, branding: branding), new UTF8Encoding(false));

    /// <summary>Opens a collapsed section: "&lt;details&gt;&lt;summary&gt;Timeline (12)&lt;/summary&gt;".</summary>
    private static void Open(StringBuilder sb, string title, int? count) =>
        sb.AppendLine($"<details class=\"section\"><summary>{WebUtility.HtmlEncode(title)}{(count is int n ? $" <span class=\"muted\">({n})</span>" : "")}</summary>");

    private static string Css(StatusColor s) => s switch
    {
        StatusColor.Red => "red",
        StatusColor.Amber => "amber",
        _ => "green",
    };

    private const string Stylesheet = """
        :root { --red:#c62828; --amber:#e08600; --green:#2e7d32; --line:#d8dce3; --muted:#5f6670; --soft:#f6f7f9; }
        body { font-family: "Segoe UI", system-ui, sans-serif; margin: 24px auto; max-width: 980px; padding: 0 16px; color:#1d2128; background:#fff; line-height:1.45; }
        h1 { font-size: 24px; margin: 0 0 2px; } h2 { font-size: 17px; margin: 28px 0 10px; }
        p { margin: 6px 0; } .muted { color:var(--muted); } .small { font-size:12px; color:var(--muted); }
        .verdict { margin:16px 0; padding:12px 16px; border-left:6px solid; background:var(--soft); border-radius:4px; }
        .verdict .headline { font-size:20px; font-weight:700; }
        .verdict.red { border-color:var(--red);} .verdict.amber { border-color:var(--amber);} .verdict.green { border-color:var(--green);}
        .warn { color:var(--amber); font-weight:600; }
        .card { border:1px solid var(--line); border-left:6px solid; border-radius:6px; padding:10px 14px; margin:10px 0; }
        .card.red { border-left-color:var(--red);} .card.amber { border-left-color:var(--amber);} .card.green { border-left-color:var(--green);}
        .card .title { font-weight:700; font-size:15px; }
        .fix { background:var(--soft); padding:6px 10px; border-radius:4px; }
        .ok { color:var(--green); }
        .dot { display:inline-block; width:10px; height:10px; border-radius:50%; margin-right:8px; background:var(--muted); }
        .dot.red { background:var(--red);} .dot.amber { background:var(--amber);} .dot.green { background:var(--green);}
        details { border:1px solid var(--line); border-radius:6px; padding:6px 12px; margin:6px 0; }
        details.issue { border:none; border-bottom:1px solid var(--line); border-radius:0; padding:6px 2px; }
        details.inner { margin:6px 0; }
        summary { cursor:pointer; } details.section > summary { font-weight:600; }
        table.grid { border-collapse:collapse; width:100%; font-size:13px; margin:6px 0 12px; }
        table.grid th, table.grid td { border:1px solid var(--line); padding:4px 6px; vertical-align:top; text-align:left; }
        table.grid th { background:#f0f2f5; }
        .badge { display:inline-block; padding:1px 7px; border-radius:10px; font-size:12px; color:#fff; background:#455a9c; }
        pre { white-space:pre-wrap; margin:0; font-family: Consolas, monospace; font-size:12px; }
        .nowrap { white-space:nowrap; }
        footer { margin-top:24px; font-size:12px; color:var(--muted); }
        """;
}
