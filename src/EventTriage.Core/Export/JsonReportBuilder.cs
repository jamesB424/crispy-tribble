using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using EventTriage.Core.Analysis;
using EventTriage.Core.Models;

namespace EventTriage.Core.Export;

/// <summary>Machine-readable results for RMM tools and scripts. Field names are stable; new fields may be added.</summary>
public static class JsonReportBuilder
{
    public const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // readable output; this is not embedded in HTML
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Build(TriageResult result, bool includeAllEvents = false,
        EventTriage.Core.Baselines.BaselineComparison? comparison = null)
    {
        var m = result.Machine;
        var events = result.Events.Where(e => includeAllEvents || e.Flag is not null)
            .Concat(includeAllEvents ? result.IgnoredEvents : [])
            .OrderByDescending(e => e.TimeCreated);

        var report = new
        {
            schemaVersion = SchemaVersion,
            tool = "EventTriage",
            computer = m.ComputerName,
            os = m.OsDescription,
            osBuild = m.OsBuild,
            uptimeMinutes = m.Uptime is TimeSpan u ? (long?)u.TotalMinutes : null,
            lastBoot = m.LastBoot,
            window = result.Window.Label,
            windowHours = result.Window.Duration.TotalHours,
            collectedAt = result.CollectedAt,
            elevated = result.IsElevated,
            overall = result.OverallStatus,
            topIssues = result.TopIssuesLine,
            findings = result.Findings.Select(f => new { status = f.Severity.ToString(), title = f.Title, detail = f.Detail, fix = f.Fix, time = f.Time }),
            unmatchedTop = result.UnmatchedSummary(10),
            timeline = result.Timeline.Select(t => new { time = t.Time, kind = t.Kind, text = t.Text, status = t.Status?.ToString(), count = t.Count, until = t.Until }),
            appCrashes = result.AppCrashes.Select(g => new
            {
                app = g.App, crashes = g.Crashes, hangs = g.Hangs, last = g.Last, path = g.Path, versions = g.Versions,
                modules = g.Modules.Select(mo => new { name = mo.Name, count = mo.Count, kind = mo.Kind }),
                exceptions = g.Exceptions, fix = AppCrashAnalyzer.Fix(g),
            }),
            flaggedCount = result.FlaggedCount,
            unmatchedCount = result.Events.Count(e => e.Flag is null),
            harmlessHidden = result.IgnoredEvents.Count,
            categories = result.Categories.Select(c => new
            {
                category = c.Category,
                status = c.Status,
                count = c.Count,
                lastSeen = c.LastSeen,
                issues = c.Issues.Select(i => new
                {
                    title = i.Title,
                    severity = i.EffectiveSeverity,
                    count = i.Count,
                    lastSeen = i.LastSeen,
                    escalated = i.Escalated,
                    explanation = i.Rule.Explanation,
                    fix = i.Rule.Fix,
                    details = i.TopDetails.Select(d => new { text = d.Detail, count = d.Count }),
                }),
            }),
            baseline = comparison is null ? null : new
            {
                savedAt = comparison.Baseline.SavedAt,
                eventsSince = comparison.SinceBaseline.Count,
                newKinds = comparison.NewKinds.Select(n => new { label = n.Label, count = n.Count, flagged = n.Flagged }),
                recurring = comparison.Recurring.Select(r => new { label = r.Label, count = r.Count }),
                notSeenSince = comparison.NotSeenSince,
                healthChanges = comparison.HealthChanges,
            },
            gpu = result.Gpu is not { } g ? null : new
            {
                adapters = g.Adapters.Select(a => new { name = a.Name, vendor = a.Vendor.ToString(), driverVersion = a.DriverVersion, driverDate = a.DriverDate, problemCode = a.ProblemCode }),
                liveDumps = g.LiveDumps.OrderByDescending(d => d.Dump.Time).Select(d => new
                {
                    time = d.Dump.Time, component = d.Component, path = d.Dump.Path, stopCode = $"0x{d.Dump.BugcheckCode:X8}",
                    name = d.Dump.Stop.Name, graphics = d.IsGraphics,
                }),
                olderLiveDumps = g.OlderLiveDumpCount,
                vendorFiles = g.VendorLogs.Select(f => new
                {
                    vendor = f.Vendor.ToString(), path = f.Path, lastWrite = f.LastWrite, size = f.Size, isDump = f.IsDump, errorLines = f.ErrorCount,
                    samples = f.Samples.Select(l => new { time = l.Time, text = l.Text }),
                }),
                searchedFolders = g.SearchedFolders,
                notes = g.Notes,
            },
            crashes = result.Crashes is not { } cr ? null : new
            {
                stabilityIndex = cr.StabilityIndex,
                olderDumps = cr.OlderDumpCount,
                dumps = cr.Dumps.OrderByDescending(d => d.Time).Select(d => new
                {
                    time = d.Time,
                    path = d.Path,
                    kind = d.Kind,
                    stopCode = $"0x{d.BugcheckCode:X8}",
                    name = d.Stop.Name,
                    meaning = d.Stop.Meaning,
                    fix = d.Stop.Fix,
                    parameters = d.Parameters.Select(p => $"0x{p:X}"),
                }),
                changes = cr.Changes.OrderByDescending(c => c.Time).Select(c => new { time = c.Time, product = c.Product, source = c.Source, message = c.Message, isStoreApp = c.IsStoreApp }),
                notes = cr.Notes,
            },
            health = result.Health.Select(h => new
            {
                name = h.Name,
                status = h.StatusWord,
                value = h.Value,
                detail = h.Detail,
                fix = h.Fix,
            }),
            logs = result.LogStatuses.Select(s => new
            {
                log = s.LogName,
                outcome = s.Outcome,
                events = s.EventCount,
                message = s.Message,
            }),
            events = events.Select(e => new
            {
                time = e.TimeCreated,
                log = e.LogName,
                source = e.DisplaySource,
                provider = e.ProviderName,
                eventId = e.EventId,
                level = e.Level,
                category = e.Flag?.Category,
                issue = e.Flag?.Title,
                details = e.Flag?.Details,
                harmless = e.Ignored?.Reason,
                message = e.Message,
            }),
        };

        return JsonSerializer.Serialize(report, Options);
    }
}
