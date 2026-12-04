using System.Text.RegularExpressions;
using EventTriage.Core.Crashes;
using EventTriage.Core.Gpu;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Core.Analysis;

/// <summary>One line in the timeline. Repeats close together are folded into one line with a count.</summary>
public sealed record TimelineEntry(DateTime Time, string Kind, string Text, StatusColor? Status = null, int Count = 1, DateTime? Until = null)
{
    /// <summary>"2026-12-03 10:15  Driver installed: nvlddmkm (x3 until 10:40)".</summary>
    public string CountText => Count <= 1 ? "" : Until is DateTime u ? $"x{Count} until {u:HH:mm}" : $"x{Count}";
}

/// <summary>
/// Informational System events that only matter for the timeline: boots, shutdowns and who asked for them, sleep,
/// installed updates, drivers and services. They're collected by provider and ID so other providers' events
/// with the same IDs aren't pulled in.
/// </summary>
public static class TimelineMarkers
{
    private sealed record Marker(string Provider, int[] Ids);

    private static readonly Marker[] Markers =
    [
        new("Microsoft-Windows-Kernel-General", [12, 13]),
        new("User32", [1074]),
        new("Microsoft-Windows-Kernel-Power", [42, 107]),
        new("Microsoft-Windows-WindowsUpdateClient", [19]),
        new("Microsoft-Windows-UserPnp", [20001]),
        new("Service Control Manager", [7045]),
    ];

    /// <summary>XPath conditions for the System log query, one per provider.</summary>
    public static IReadOnlyList<string> SystemConditions { get; } =
        Markers.Select(m => $"Provider[@Name='{m.Provider}'] and ({string.Join(" or ", m.Ids.Select(i => $"EventID={i}"))})").ToList();

    public static bool IsMarker(TriageEvent e) =>
        e.LogName.Equals("System", StringComparison.OrdinalIgnoreCase) &&
        Markers.Any(m => m.Ids.Contains(e.EventId) && SourceName.Normalize(m.Provider) == SourceName.Normalize(e.ProviderName));
}

public static partial class TimelineBuilder
{
    /// <summary>Events of the same kind and text closer together than this are folded into one line.</summary>
    public static readonly TimeSpan FoldWithin = TimeSpan.FromMinutes(60);

    [GeneratedRegex(@"install driver (?<driver>\S+) for Device Instance ID (?<device>\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex DriverInstall();

    [GeneratedRegex(@"^[0-9A-Z]{12}-")]
    private static partial Regex StoreApp();

    /// <summary>Newest first.</summary>
    public static IReadOnlyList<TimelineEntry> Build(IReadOnlyList<TriageEvent> markers, IReadOnlyList<TriageEvent> events, CrashInsight? crashes, GpuInsight? gpu, int max = 300)
    {
        var raw = new List<TimelineEntry>();

        foreach (var e in markers)
        {
            if (Marker(e) is { } entry) raw.Add(entry);
        }

        var restarts = FindingsBuilder.Restarts(events);
        foreach (var r in restarts)
        {
            var dump = crashes?.Dumps.Where(d => (d.Time - r.When).Duration() <= TimeSpan.FromMinutes(15)).OrderBy(d => (d.Time - r.When).Duration()).FirstOrDefault();
            var code = dump?.BugcheckCode ?? r.Bugcheck;
            var text = code is > 0
                ? $"Blue screen {StopCodes.Lookup(code.Value).Name} (0x{code:X})" + (dump is null ? "" : $", dump {dump.FileName}")
                : r.KernelPower is null ? "Unexpected shutdown" : r.Bugcheck == 0 ? "Unexpected restart, no blue screen (power loss or hard reset)" : "Unexpected restart (cause not recorded)";
            raw.Add(new TimelineEntry(r.When, code is > 0 ? "Blue screen" : "Unexpected restart", text, StatusColor.Red));
        }
        foreach (var d in crashes?.Dumps ?? [])
        {
            if (restarts.Any(r => (d.Time - r.When).Duration() <= TimeSpan.FromMinutes(15))) continue;
            raw.Add(new TimelineEntry(d.Time, "Blue screen", $"Crash dump {d.StopText} ({d.FileName})", StatusColor.Red));
        }
        foreach (var c in crashes?.NotableChanges ?? [])
            raw.Add(new TimelineEntry(c.Time, "Software change", $"{c.Product}: {c.Message}"));
        foreach (var d in gpu?.GraphicsLiveDumps ?? [])
            raw.Add(new TimelineEntry(d.Dump.Time, "Graphics hang", $"Live dump {d.Dump.Stop.Name} ({d.Component})", StatusColor.Amber));

        foreach (var e in events)
        {
            if (e.Flag is not { } f) continue;
            if (IsRestartEvent(e)) continue; // already shown as the restart line
            var kind = f.Category switch
            {
                "App crashes / hangs" => "App crash",
                FindingsBuilder.HardwareCategory => "Hardware",
                FindingsBuilder.DiskCategory => "Disk",
                FindingsBuilder.GpuCategory => "Graphics",
                "Network / DNS" => "Network",
                FindingsBuilder.BootCategory => "Boot",
                "Windows Update" => "Update failed",
                _ => null,
            };
            // Keep the timeline about what changed and what broke: serious issues anywhere, plus the kinds above.
            if (kind is null && f.Severity < RuleSeverity.High) continue;
            if (kind == "Boot" && e.EventId is not (100 or 200)) continue; // culprits are in the finding
            var text = f.Title + (string.IsNullOrWhiteSpace(f.Details) ? "" : $": {f.Details}");
            if (kind == "App crash") text = AppCrashText(e) ?? text;
            raw.Add(new TimelineEntry(e.TimeCreated, kind ?? f.Category, text, InvestigationStatus(f.Severity)));
        }

        return Fold(raw).OrderByDescending(t => t.Time).Take(max).ToList();
    }

    private static bool IsRestartEvent(TriageEvent e)
    {
        var src = SourceName.Normalize(e.ProviderName);
        return e.EventId == 41 && src == SourceName.Normalize("Kernel-Power") ||
               e.EventId == 6008 && src == SourceName.Normalize("EventLog") ||
               e.EventId == 1001 && (SourceName.Normalize(e.DisplaySource) == SourceName.Normalize("BugCheck") || src == SourceName.Normalize("WER-SystemErrorReporting"));
    }

    private static StatusColor InvestigationStatus(RuleSeverity s) => s >= RuleSeverity.High ? StatusColor.Red : StatusColor.Amber;

    private static string? AppCrashText(TriageEvent e)
    {
        var g = AppCrashAnalyzer.Build([e]).FirstOrDefault();
        if (g is null) return null;
        return g.Hangs > 0 ? $"{g.App} stopped responding" : g.TopModule is { } m ? $"{g.App} crashed in {m.Name} ({m.Kind})" : $"{g.App} crashed";
    }

    private static TimelineEntry? Marker(TriageEvent e)
    {
        var data = EventDataParser.Parse(e.Xml);
        var provider = SourceName.Normalize(e.ProviderName);
        switch (e.EventId)
        {
            case 12 when provider == SourceName.Normalize("Kernel-General"):
                return new TimelineEntry(e.TimeCreated, "Boot", "Windows started");
            case 13 when provider == SourceName.Normalize("Kernel-General"):
                return new TimelineEntry(e.TimeCreated, "Shutdown", "Windows shut down cleanly");
            case 1074:
            {
                var d = data.Ordered;
                string? At(int i) => i < d.Count && !string.IsNullOrWhiteSpace(d[i]) ? d[i].Trim() : null;
                // "C:\Program Files\Tool\tool.exe (PC01)": drop the computer name, keep the file name.
                var process = At(0) is string p ? Regex.Replace(p, @"\s*\([^)]*\)$", "").Split('\\', '/')[^1] : "unknown process";
                var what = At(4) ?? "restart";
                var user = At(6);
                var reason = At(2);
                var comment = At(5);
                var text = $"{Capitalise(what)} requested by {(user is null ? "" : user + " via ")}{process}" +
                           (reason is null ? "" : $": {reason}") + (comment is null ? "" : $" ({comment})");
                return new TimelineEntry(e.TimeCreated, "Restart requested", text);
            }
            case 42 when provider == SourceName.Normalize("Kernel-Power"):
                return new TimelineEntry(e.TimeCreated, "Sleep", "Went to sleep");
            case 107 when provider == SourceName.Normalize("Kernel-Power"):
                return new TimelineEntry(e.TimeCreated, "Sleep", "Woke from sleep");
            case 19:
            {
                var title = data.Get("updateTitle") ?? e.ShortMessage;
                if (StoreApp().IsMatch(title)) return null; // Store app updates: noise, as in the changes list
                return new TimelineEntry(e.TimeCreated, "Update installed", title);
            }
            case 20001:
            {
                var m = DriverInstall().Match(e.Message);
                var text = m.Success ? $"{m.Groups["driver"].Value} for {ShortDevice(m.Groups["device"].Value)}" : e.ShortMessage;
                return new TimelineEntry(e.TimeCreated, "Driver installed", text);
            }
            case 7045:
            {
                var name = data.Get("ServiceName") ?? (data.Ordered.Count > 0 ? data.Ordered[0] : null) ?? "unknown";
                var image = data.Get("ImagePath") ?? (data.Ordered.Count > 1 ? data.Ordered[1] : null);
                return new TimelineEntry(e.TimeCreated, "Service installed", name + (string.IsNullOrWhiteSpace(image) ? "" : $" ({image.Trim()})"));
            }
        }
        return null;
    }

    /// <summary>"PCI\VEN_10DE&amp;DEV_2684&amp;SUBSYS..\4&amp;..." becomes "PCI\VEN_10DE&amp;DEV_2684".</summary>
    private static string ShortDevice(string id)
    {
        var parts = id.Split('\\');
        if (parts.Length < 2) return id;
        var hw = parts[1].Split('&');
        return parts[0] + "\\" + string.Join("&", hw.Take(2)).TrimEnd('.');
    }

    private static string Capitalise(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>Folds same kind+text entries that follow each other within <see cref="FoldWithin"/>.</summary>
    public static IEnumerable<TimelineEntry> Fold(IEnumerable<TimelineEntry> entries)
    {
        var open = new Dictionary<(string, string), TimelineEntry>();
        var done = new List<TimelineEntry>();
        foreach (var e in entries.OrderBy(e => e.Time))
        {
            var key = (e.Kind, e.Text);
            if (open.TryGetValue(key, out var prev) && e.Time - (prev.Until ?? prev.Time) <= FoldWithin)
            {
                open[key] = prev with { Count = prev.Count + e.Count, Until = e.Time, Status = Worst(prev.Status, e.Status) };
                continue;
            }
            if (prev is not null) done.Add(prev);
            open[key] = e;
        }
        done.AddRange(open.Values);
        return done;
    }

    private static StatusColor? Worst(StatusColor? a, StatusColor? b) => a is null ? b : b is null ? a : (StatusColor)Math.Max((int)a, (int)b);
}
