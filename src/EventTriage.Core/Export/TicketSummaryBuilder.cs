using System.Text;
using EventTriage.Core.Analysis;
using EventTriage.Core.Models;

namespace EventTriage.Core.Export;

/// <summary>Plain-text summary formatted to paste into a PSA ticket.</summary>
public static class TicketSummaryBuilder
{
    public static string Build(TriageResult result, int maxDetailsPerIssue = 3, bool includeFixes = true,
        EventTriage.Core.Baselines.BaselineComparison? comparison = null, int maxTimeline = 15)
    {
        var sb = new StringBuilder();
        var m = result.Machine;

        sb.AppendLine("EventTriage summary");
        sb.AppendLine("===================");
        sb.AppendLine($"Computer:    {m.ComputerName}");
        sb.AppendLine($"OS:          {m.OsDescription} (build {m.OsBuild})");
        sb.AppendLine($"Uptime:      {Format.Duration(m.Uptime)}" + (m.LastBoot is DateTime boot ? $" (last boot {Format.Timestamp(boot)})" : ""));
        sb.AppendLine($"Time window: {result.Window.Label} (to {Format.Timestamp(result.CollectedAt)})");
        sb.AppendLine($"Overall:     {StatusWord(result.OverallStatus)}. {result.TopIssuesLine}");
        sb.AppendLine();

        if (result.Findings.Count > 0)
        {
            sb.AppendLine("Findings:");
            foreach (var f in result.Findings)
            {
                sb.AppendLine($"  [{StatusWord(f.Severity).ToUpperInvariant()}] {f.Title}");
                if (!string.IsNullOrWhiteSpace(f.Detail)) sb.AppendLine($"      {f.Detail}");
                if (includeFixes && !string.IsNullOrWhiteSpace(f.Fix)) sb.AppendLine($"      Fix: {f.Fix}");
            }
            sb.AppendLine();
        }

        if (comparison is not null)
        {
            foreach (var line in comparison.SummaryLines()) sb.AppendLine(line);
            sb.AppendLine();
        }

        if (result.Health.Count > 0)
        {
            sb.AppendLine("Health:");
            foreach (var h in result.Health)
            {
                sb.AppendLine($"  [{h.StatusWord.ToUpperInvariant()}] {h.Text}");
                if (h.Status is StatusColor.Red or StatusColor.Amber)
                {
                    if (!string.IsNullOrWhiteSpace(h.Detail)) sb.AppendLine($"      {h.Detail}");
                    if (includeFixes && !string.IsNullOrWhiteSpace(h.Fix)) sb.AppendLine($"      Fix: {h.Fix}");
                }
            }
            sb.AppendLine();
        }

        if (result.Crashes is { } crashes && (crashes.Dumps.Count > 0 || crashes.Changes.Count > 0))
        {
            if (crashes.Dumps.Count > 0)
            {
                sb.AppendLine("Crash dumps:");
                foreach (var d in crashes.Dumps.OrderByDescending(d => d.Time).Take(5))
                    sb.AppendLine($"  {Format.Timestamp(d.Time)}  {d.StopText}  ({d.FileName})");
                if (crashes.Dumps.Count > 5) sb.AppendLine($"  ...and {crashes.Dumps.Count - 5} more");
            }
            var notable = crashes.NotableChanges;
            if (notable.Count > 0 || crashes.StoreAppChangeCount > 0)
            {
                sb.AppendLine("Software changes in window (Reliability Monitor):");
                foreach (var c in notable.OrderByDescending(c => c.Time).Take(8))
                    sb.AppendLine($"  {c.Text}");
                if (notable.Count > 8) sb.AppendLine($"  ...and {notable.Count - 8} more");
                if (crashes.StoreAppChangeCount > 0)
                    sb.AppendLine($"  ({crashes.StoreAppChangeCount} Microsoft Store app update(s) not shown)");
            }
            sb.AppendLine();
        }

        if (result.Gpu is { } gpu && (gpu.LiveDumps.Count > 0 || gpu.VendorLogs.Count > 0 || gpu.Adapters.Count > 0))
        {
            sb.AppendLine("Graphics:");
            foreach (var a in gpu.Adapters)
                sb.AppendLine($"  {a.Text}");
            foreach (var d in gpu.LiveDumps.OrderByDescending(d => d.Dump.Time).Take(5))
                sb.AppendLine($"  Live dump {Format.Timestamp(d.Dump.Time)}  {d.Dump.StopText}  ({d.Component}\\{d.Dump.FileName})");
            if (gpu.LiveDumps.Count > 5) sb.AppendLine($"  ...and {gpu.LiveDumps.Count - 5} more live dumps");
            foreach (var f in gpu.VendorLogs.Take(4))
            {
                sb.AppendLine(f.IsDump
                    ? $"  {GpuVendorName(f)} crash dump {f.Path} ({Format.Timestamp(f.LastWrite)})"
                    : $"  {GpuVendorName(f)} log {f.Path}: {f.ErrorCount} error line(s), last written {Format.Timestamp(f.LastWrite)}");
                foreach (var line in f.Samples.TakeLast(2))
                    sb.AppendLine($"      {line.Text}");
            }
            if (gpu.VendorLogs.Count > 4) sb.AppendLine($"  ...and {gpu.VendorLogs.Count - 4} more vendor log/dump files");
            sb.AppendLine();
        }

        if (result.Timeline.Count > 0)
        {
            sb.AppendLine("Timeline (newest first):");
            foreach (var t in result.Timeline.Take(maxTimeline))
                sb.AppendLine($"  {Format.Timestamp(t.Time)}  {t.Kind,-18} {t.Text}" + (t.Count > 1 ? $" ({t.CountText})" : ""));
            if (result.Timeline.Count > maxTimeline) sb.AppendLine($"  ...and {result.Timeline.Count - maxTimeline} earlier entries (see the HTML report)");
            sb.AppendLine();
        }

        if (result.AppCrashes.Count > 0)
        {
            sb.AppendLine("App crashes and hangs (by program and faulting module):");
            foreach (var g in result.AppCrashes.Take(6))
                sb.AppendLine($"  {g.Text} (last {Format.Timestamp(g.Last)})");
            if (result.AppCrashes.Count > 6) sb.AppendLine($"  ...and {result.AppCrashes.Count - 6} more program(s)");
            sb.AppendLine();
        }

        var hits = result.Categories.Where(c => c.Count > 0).ToList();
        if (hits.Count == 0)
        {
            sb.AppendLine("No known issues flagged.");
        }
        else
        {
            sb.AppendLine("Flagged issues:");
            foreach (var c in hits.OrderByDescending(c => c.Status).ThenByDescending(c => c.Count))
            {
                sb.AppendLine($"[{StatusWord(c.Status).ToUpperInvariant()}] {c.Category}: {c.Count} event(s), last seen {Format.Timestamp(c.LastSeen)}");
                foreach (var i in c.Issues)
                {
                    sb.AppendLine($"  - {i.Title}: {i.Count}x, last {Format.Timestamp(i.LastSeen)}" + (i.Escalated ? " (above threshold)" : ""));
                    foreach (var (detail, count) in i.TopDetails.Take(maxDetailsPerIssue))
                        sb.AppendLine($"      {detail}" + (count > 1 ? $" ({count}x)" : ""));
                    if (i.TopDetails.Count > maxDetailsPerIssue)
                        sb.AppendLine($"      ...and {i.TopDetails.Count - maxDetailsPerIssue} more");
                    if (includeFixes && !string.IsNullOrWhiteSpace(i.Rule.Fix))
                        sb.AppendLine($"      Fix: {i.Rule.Fix}");
                }
            }
        }

        var unflagged = result.Events.Count(e => e.Flag is null);
        sb.AppendLine();
        sb.AppendLine($"Other Critical/Error events not matching a known rule: {unflagged}" + (unflagged > 0 ? $" ({result.UnmatchedSummary()})" : ""));
        if (result.IgnoredEvents.Count > 0)
            sb.AppendLine($"Known-harmless events hidden: {result.IgnoredEvents.Count} ({result.IgnoredSummary()})");

        foreach (var s in result.LogStatuses.Where(s => s.Outcome != LogOutcome.Success))
            sb.AppendLine($"Note: {s.LogName} log {Describe(s)}");

        return sb.ToString().TrimEnd() + Environment.NewLine;
    }

    public static string StatusWord(StatusColor status) => status switch
    {
        StatusColor.Red => "Red",
        StatusColor.Amber => "Amber",
        _ => "Green",
    };

    public static string Describe(LogCollectionStatus s) => s.Outcome switch
    {
        LogOutcome.Skipped => "skipped" + (s.Message is null ? "" : $" ({s.Message})"),
        LogOutcome.AccessDenied => "not read: access denied" + (s.Message is null ? "" : $" ({s.Message})"),
        LogOutcome.NotFound => "not found",
        LogOutcome.Failed => "failed" + (s.Message is null ? "" : $": {s.Message}"),
        _ => "OK",
    };

    private static string GpuVendorName(EventTriage.Core.Gpu.VendorLogFile f) => EventTriage.Core.Gpu.GpuVendors.Name(f.Vendor);
}
