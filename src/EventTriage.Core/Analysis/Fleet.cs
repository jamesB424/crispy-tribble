using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using EventTriage.Core.Export;
using EventTriage.Core.Models;

namespace EventTriage.Core.Analysis;

/// <summary>One computer in a multi-PC scan: its result, or why it couldn't be scanned.</summary>
public sealed record FleetRow(string Computer, TriageResult? Result, string? Error, TimeSpan Duration)
{
    public bool Failed => Result is null;

    /// <summary>Red, Amber, Green, or null when the scan failed.</summary>
    public StatusColor? Status => Result?.OverallStatus;

    public string StatusWord => Result is null ? "Failed" : TicketSummaryBuilder.StatusWord(Result.OverallStatus);

    /// <summary>The first red finding, else the top issues line, else the error.</summary>
    public string Headline => Result is null
        ? Error ?? "Scan failed"
        : Result.Findings.FirstOrDefault(f => f.Severity == StatusColor.Red)?.Title is { } red
            ? red + (Result.Findings.Count(f => f.Severity == StatusColor.Red) > 1 ? $" (+{Result.Findings.Count(f => f.Severity == StatusColor.Red) - 1} more red)" : "")
            : Result.TopIssuesLine;

    public int RedFindings => Result?.Findings.Count(f => f.Severity == StatusColor.Red) ?? 0;
    public int AmberFindings => Result?.Findings.Count(f => f.Severity == StatusColor.Amber) ?? 0;
}

/// <summary>Builds the one-table view of a multi-PC scan in text, CSV, HTML and JSON. Worst machines first.</summary>
public static class FleetReport
{
    public static IReadOnlyList<FleetRow> Sort(IEnumerable<FleetRow> rows) =>
        rows.OrderBy(r => r.Failed ? 1 : 0)
            .ThenByDescending(r => r.Status ?? StatusColor.Green)
            .ThenByDescending(r => r.RedFindings).ThenByDescending(r => r.AmberFindings)
            .ThenBy(r => r.Computer, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Worst status across the scan. Failed scans count as amber unless every scan failed.</summary>
    public static StatusColor? Overall(IReadOnlyList<FleetRow> rows)
    {
        if (rows.Count == 0 || rows.All(r => r.Failed)) return null;
        var worst = rows.Where(r => !r.Failed).Max(r => r.Status!.Value);
        return rows.Any(r => r.Failed) && worst == StatusColor.Green ? StatusColor.Amber : worst;
    }

    public static string Counts(IReadOnlyList<FleetRow> rows)
    {
        var parts = new List<string>
        {
            $"{rows.Count(r => r.Status == StatusColor.Red)} red",
            $"{rows.Count(r => r.Status == StatusColor.Amber)} amber",
            $"{rows.Count(r => r.Status == StatusColor.Green)} green",
        };
        var failed = rows.Count(r => r.Failed);
        if (failed > 0) parts.Add($"{failed} failed");
        return $"{rows.Count} computer(s): " + string.Join(", ", parts);
    }

    public static string Text(IReadOnlyList<FleetRow> rows, TimeWindow window, DateTime at)
    {
        var sorted = Sort(rows);
        var width = Math.Clamp(sorted.Select(r => r.Computer.Length).DefaultIfEmpty(8).Max(), 8, 30);
        var sb = new StringBuilder();
        sb.AppendLine("EventTriage multi-PC scan");
        sb.AppendLine("=========================");
        sb.AppendLine($"Time window: {window.Label} (to {Format.Timestamp(at)})");
        sb.AppendLine(Counts(sorted));
        sb.AppendLine();
        sb.AppendLine($"{"Status",-7} {"Computer".PadRight(width)} {"Uptime",-9} Headline");
        sb.AppendLine($"{new string('-', 7)} {new string('-', width)} {new string('-', 9)} {new string('-', 40)}");
        foreach (var r in sorted)
        {
            var uptime = r.Result?.Machine.Uptime is TimeSpan u ? Format.Duration(u) : "-";
            sb.AppendLine($"{r.StatusWord.ToUpperInvariant(),-7} {Trim(r.Computer, width).PadRight(width)} {Trim(uptime, 9),-9} {r.Headline}");
        }
        return sb.ToString();
    }

    public static string Csv(IReadOnlyList<FleetRow> rows)
    {
        static string Q(string? s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder();
        sb.AppendLine("Computer,Status,Headline,RedFindings,AmberFindings,FlaggedEvents,UptimeHours,OS,Build,ScanSeconds,Error");
        foreach (var r in Sort(rows))
        {
            var m = r.Result?.Machine;
            sb.AppendLine(string.Join(",",
                Q(r.Computer), Q(r.StatusWord), Q(r.Result is null ? "" : r.Headline), r.RedFindings, r.AmberFindings, r.Result?.FlaggedCount ?? 0,
                m?.Uptime is TimeSpan u ? ((int)u.TotalHours).ToString() : "", Q(m?.OsDescription), Q(m?.OsBuild),
                ((int)r.Duration.TotalSeconds).ToString(), Q(r.Error)));
        }
        return sb.ToString();
    }

    /// <param name="detailLinks">Optional computer → relative path of its own HTML report.</param>
    public static string Html(IReadOnlyList<FleetRow> rows, TimeWindow window, DateTime at, IReadOnlyDictionary<string, string>? detailLinks = null,
        EventTriage.Core.Export.ReportBranding? branding = null)
    {
        static string H(string? s) => WebUtility.HtmlEncode(s ?? "");
        var sorted = Sort(rows);
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        sb.AppendLine("<title>EventTriage multi-PC scan</title><style>");
        sb.AppendLine("""
            :root { --red:#c62828; --amber:#ef8f00; --green:#2e7d32; --grey:#6b7280; --line:#d8dce3; }
            body { font-family:"Segoe UI",system-ui,sans-serif; margin:24px; color:#1d2128; background:#fff; }
            h1 { font-size:22px; margin:0 0 6px; } p { margin:4px 0 12px; color:#5f6670; }
            table { border-collapse:collapse; width:100%; font-size:13px; }
            th, td { border:1px solid var(--line); padding:5px 7px; text-align:left; vertical-align:top; }
            th { background:#f0f2f5; }
            .badge { display:inline-block; min-width:52px; text-align:center; padding:1px 8px; border-radius:10px; color:#fff; font-size:12px; }
            .Red { background:var(--red);} .Amber { background:var(--amber);} .Green { background:var(--green);} .Failed { background:var(--grey);}
            .small { color:#5f6670; font-size:12px; } .nowrap { white-space:nowrap; }
            """);
        if (branding is { IsEmpty: false }) sb.AppendLine(EventTriage.Core.Export.ReportBranding.Css);
        sb.AppendLine("</style></head><body>");
        if (branding is { IsEmpty: false }) sb.AppendLine(branding.HtmlHeader());
        sb.AppendLine("<h1>EventTriage multi-PC scan</h1>");
        sb.AppendLine($"<p>{H(window.Label)} to {H(Format.Timestamp(at))}. {H(Counts(sorted))}.</p>");
        sb.AppendLine("<table><thead><tr><th>Status</th><th>Computer</th><th>Headline</th><th>Findings</th><th>Uptime</th><th>OS</th></tr></thead><tbody>");
        foreach (var r in sorted)
        {
            var name = detailLinks is not null && detailLinks.TryGetValue(r.Computer, out var link)
                ? $"<a href=\"{H(link)}\">{H(r.Computer)}</a>" : H(r.Computer);
            var findings = r.Result is null ? "" : string.Join("<br>", r.Result.Findings.Take(4).Select(f => $"<span class=\"badge {f.Severity}\">{f.Severity}</span> {H(f.Title)}"));
            var m = r.Result?.Machine;
            sb.AppendLine($"<tr><td><span class=\"badge {r.StatusWord}\">{H(r.StatusWord)}</span></td><td class=\"nowrap\">{name}</td><td>{H(r.Headline)}</td>" +
                          $"<td>{findings}</td><td class=\"nowrap\">{H(m?.Uptime is TimeSpan u ? Format.Duration(u) : "")}</td>" +
                          $"<td class=\"small\">{H(m is null ? "" : $"{m.OsDescription} ({m.OsBuild})")}</td></tr>");
        }
        sb.AppendLine("</tbody></table>");
        sb.AppendLine($"<p class=\"small\">{branding?.FooterPrefix}Generated by EventTriage on {H(Format.Timestamp(at))}.</p></body></html>");
        return sb.ToString();
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Json(IReadOnlyList<FleetRow> rows, TimeWindow window, DateTime at) =>
        JsonSerializer.Serialize(new
        {
            schemaVersion = JsonReportBuilder.SchemaVersion,
            tool = "EventTriage",
            kind = "fleet",
            window = window.Label,
            collectedAt = at,
            overall = Overall(rows)?.ToString() ?? "Failed",
            summary = Counts(rows),
            computers = Sort(rows).Select(r => new
            {
                computer = r.Computer,
                status = r.StatusWord,
                headline = r.Headline,
                error = r.Error,
                scanSeconds = (int)r.Duration.TotalSeconds,
                os = r.Result?.Machine.OsDescription,
                osBuild = r.Result?.Machine.OsBuild,
                uptimeMinutes = r.Result?.Machine.Uptime is TimeSpan u ? (long?)u.TotalMinutes : null,
                topIssues = r.Result?.TopIssuesLine,
                findings = r.Result?.Findings.Select(f => new { status = f.Severity.ToString(), title = f.Title, fix = f.Fix }),
            }),
        }, JsonOptions);

    /// <summary>Computer names from text: one per line or separated by commas/semicolons/spaces; # starts a comment.</summary>
    public static IReadOnlyList<string> ParseComputerList(string text) =>
        text.Split('\n')
            .Select(line => line.Split('#')[0])
            .SelectMany(line => line.Split(new[] { ',', ';', ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(n => n.TrimStart('\\'))
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static string Trim(string s, int width) => s.Length <= width ? s : s[..(width - 3)] + "...";
}
