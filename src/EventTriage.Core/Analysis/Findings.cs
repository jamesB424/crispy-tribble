using System.Globalization;
using EventTriage.Core.Crashes;
using EventTriage.Core.Gpu;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Core.Analysis;

/// <summary>A conclusion drawn from several sources at once ("power loss at 18:20, GPU hung just before").</summary>
public sealed record Finding(StatusColor Severity, string Title, string Detail, string? Fix, DateTime? Time = null);

/// <summary>
/// Correlates events, crash dumps, live dumps and software changes into plain-English findings, so the
/// summary says what happened instead of asking the reader to line up event times themselves.
/// </summary>
public static class FindingsBuilder
{
    public const string GpuCategory = "Display / drivers";
    public const string HardwareCategory = "Hardware errors";
    public const string DiskCategory = "Disk / storage";

    /// <summary>How far back from a crash to look for graphics trouble.</summary>
    public static readonly TimeSpan GpuLookback = TimeSpan.FromMinutes(60);

    private static readonly TimeSpan SameRestart = TimeSpan.FromMinutes(10);

    public static IReadOnlyList<Finding> Build(IReadOnlyList<TriageEvent> events, CrashInsight? crashes, GpuInsight? gpu, int maxRestarts = 5)
    {
        var findings = new List<Finding>();
        var gpuEvents = events.Where(IsGpuEvent).OrderBy(e => e.TimeCreated).ToList();
        var liveDumps = gpu?.GraphicsLiveDumps.ToList() ?? [];
        var hardware = events.Where(IsHardwareEvent).OrderBy(e => e.TimeCreated).ToList();

        foreach (var restart in Restarts(events).Take(maxRestarts))
            findings.Add(DescribeRestart(restart, crashes, gpuEvents, liveDumps, gpu, hardware));

        if (HardwareTrouble(hardware) is { } hw) findings.Add(hw);
        if (NetworkDrops(events) is { } net) findings.Add(net);

        if (GpuTrouble(gpuEvents, liveDumps, gpu) is { } trouble) findings.Add(trouble);
        if (DriverChange(crashes, gpuEvents, liveDumps) is { } change) findings.Add(change);

        return findings;
    }

    public static bool IsGpuEvent(TriageEvent e) => e.Flag?.Rule.Category == GpuCategory;

    /// <summary>
    /// Hardware errors (WHEA, memory test, CPU throttling) and the serious disk events (bad blocks, predicted
    /// failure, controller errors). Disk retries and resets of Medium severity and below are left out: on their
    /// own they're too common to call a hardware fault.
    /// </summary>
    public static bool IsHardwareEvent(TriageEvent e) => e.Flag?.Rule is { } r &&
        (r.Category == HardwareCategory && r.Severity >= RuleSeverity.Medium ||
         r.Category == DiskCategory && r.Severity >= RuleSeverity.High && r.AllSources.Any(s => s.Equals("disk", StringComparison.OrdinalIgnoreCase)));

    /// <summary>One unclean restart: the Kernel-Power 41 logged at boot and the EventLog 6008 that goes with it.</summary>
    public sealed record Restart(TriageEvent? KernelPower, TriageEvent? Unexpected, DateTime? ShutdownTime, uint? Bugcheck)
    {
        /// <summary>When it went down: the 6008's "previous shutdown" time, else when Windows logged it.</summary>
        public DateTime When => ShutdownTime ?? (KernelPower ?? Unexpected)!.TimeCreated;
    }

    public static IReadOnlyList<Restart> Restarts(IReadOnlyList<TriageEvent> events)
    {
        var kp = events.Where(e => e.EventId == 41 && SourceName.Normalize(e.ProviderName) == SourceName.Normalize("Kernel-Power"))
            .OrderByDescending(e => e.TimeCreated).ToList();
        var unexpected = events.Where(e => e.EventId == 6008 && SourceName.Normalize(e.ProviderName) == SourceName.Normalize("EventLog"))
            .OrderByDescending(e => e.TimeCreated).ToList();

        var used = new HashSet<TriageEvent>();
        var list = new List<Restart>();
        foreach (var k in kp)
        {
            var match = unexpected.Where(u => !used.Contains(u) && (u.TimeCreated - k.TimeCreated).Duration() <= SameRestart)
                .OrderBy(u => (u.TimeCreated - k.TimeCreated).Duration()).FirstOrDefault();
            if (match is not null) used.Add(match);
            list.Add(new Restart(k, match, match is null ? null : ShutdownTimeOf(match), BugcheckOf(k)));
        }
        foreach (var u in unexpected.Where(u => !used.Contains(u)))
            list.Add(new Restart(null, u, ShutdownTimeOf(u), null));
        return list.OrderByDescending(r => r.When).ToList();
    }

    public static uint? BugcheckOf(TriageEvent kernelPower)
    {
        var v = EventDataParser.Parse(kernelPower.Xml).Get("BugcheckCode");
        if (v is null) return null;
        v = v.Trim();
        if (v.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(v[2..], NumberStyles.HexNumber, null, out var h) ? h : null;
        return ulong.TryParse(v, out var d) ? (uint)d : null;
    }

    /// <summary>EventLog 6008 stores the previous shutdown's time and date as text in the PC's locale.</summary>
    public static DateTime? ShutdownTimeOf(TriageEvent e)
    {
        var data = EventDataParser.Parse(e.Xml).Ordered;
        if (data.Count < 2) return null;
        var text = TextCleanup.StripBidiMarks($"{data[1]} {data[0]}").Trim();
        foreach (var culture in new[] { CultureInfo.CurrentCulture, CultureInfo.InvariantCulture, CultureInfo.GetCultureInfo("en-US") })
        {
            if (DateTime.TryParse(text, culture, DateTimeStyles.AllowWhiteSpaces, out var t) && t <= e.TimeCreated.AddMinutes(1) && t > e.TimeCreated.AddDays(-60))
                return t;
        }
        return null;
    }

    private static Finding DescribeRestart(Restart r, CrashInsight? crashes, List<TriageEvent> gpuEvents, List<LiveDump> liveDumps, GpuInsight? gpu,
        List<TriageEvent> hardware)
    {
        var at = r.When;
        var dump = crashes?.Dumps.Where(d => (d.Time - at).Duration() <= TimeSpan.FromMinutes(15)).OrderBy(d => (d.Time - at).Duration()).FirstOrDefault();
        var code = dump?.BugcheckCode ?? r.Bugcheck;
        var blueScreen = code is > 0;

        var gpuBefore = gpuEvents.Where(e => e.TimeCreated <= at.AddMinutes(1) && e.TimeCreated >= at - GpuLookback).ToList();
        var dumpsBefore = liveDumps.Where(d => d.Dump.Time <= at.AddMinutes(1) && d.Dump.Time >= at - GpuLookback).ToList();
        var gpuRelated = gpuBefore.Count > 0 || dumpsBefore.Count > 0 || (code is uint c && StopCodes.IsGraphics(c));
        var hwBefore = hardware.Where(e => e.TimeCreated <= at.AddMinutes(1) && e.TimeCreated >= at - GpuLookback).ToList();

        var detail = new List<string>();
        var pieces = new List<string>();
        if (r.KernelPower is not null) pieces.Add($"Kernel-Power 41 at {T(r.KernelPower.TimeCreated)} (bugcheck {(r.Bugcheck is uint b ? (b == 0 ? "0" : $"0x{b:X}") : "unknown")})");
        if (r.Unexpected is not null) pieces.Add(r.ShutdownTime is DateTime st ? $"EventLog 6008 'previous shutdown at {T(st)} was unexpected'" : "EventLog 6008 'previous shutdown was unexpected'");
        if (pieces.Count > 0) detail.Add(string.Join(" and ", pieces) + (pieces.Count > 1 ? " are the same restart." : "."));
        if (dump is not null) detail.Add($"Crash dump {dump.FileName}: {dump.StopText}. {dump.Stop.Meaning}");
        if (gpuBefore.Count > 0 || dumpsBefore.Count > 0)
            detail.Add("Graphics trouble in the hour before: " + GpuSummary(gpuBefore, dumpsBefore) + ".");
        if (hwBefore.Count > 0)
            detail.Add("Hardware errors in the hour before: " + EventSummary(hwBefore) + ".");

        string title, fix;
        var vendor = gpu?.PrimaryVendor ?? GpuVendor.Other;
        if (blueScreen)
        {
            var stop = StopCodes.Lookup(code!.Value);
            title = $"Blue screen {stop.Name} (0x{code:X}) at {T(at)}";
            fix = stop.Fix;
            if (hwBefore.Count > 0 && !gpuRelated)
                fix = $"Hardware errors came first, so start there: {HardwareFix(hwBefore)} Then: {fix}";
        }
        else if (gpuRelated)
        {
            title = $"Hard reset at {T(at)} right after the graphics driver hung (no blue screen)";
            fix = GpuFix(vendor) + " A hard reset during a GPU hang also points at the power supply: check the PSU and its PCIe cables, especially if it happens in games.";
        }
        else if (hwBefore.Count > 0)
        {
            title = $"Hard reset at {T(at)} after hardware errors (no blue screen)";
            fix = HardwareFix(hwBefore) + " If it keeps happening, also check the PSU: unstable power shows up as hardware errors too.";
        }
        else
        {
            title = $"Power loss or hard reset at {T(at)} (no blue screen)";
            fix = "Power, not software: check the PSU and UPS, power cables and wall socket, CPU/GPU temperatures, and whether someone held the power button. A PC that froze completely and was reset looks the same.";
            if (r.Bugcheck is null)
            {
                title = r.KernelPower is null ? $"Unexpected shutdown at {T(at)}" : $"Unexpected restart at {T(at)} (cause not recorded)";
                fix = "No blue screen or crash dump was found for it, so treat it as a power problem first: " + fix;
            }
        }
        return new Finding(StatusColor.Red, title, string.Join(" ", detail), fix, at);
    }

    /// <summary>One finding for all hardware errors in the window: what failed, how often, and the first fix to try.</summary>
    private static Finding? HardwareTrouble(List<TriageEvent> hardware)
    {
        if (hardware.Count == 0) return null;
        var worst = hardware.Max(e => e.Flag!.Rule.Severity);
        var escalated = hardware.GroupBy(e => e.Flag!.Rule).Any(g => g.Key.EscalateAtCount is int n && g.Count() >= n);
        var severity = worst >= RuleSeverity.High || escalated ? StatusColor.Red : StatusColor.Amber;
        var kinds = hardware.GroupBy(e => e.Flag!.Rule.DisplayTitle).OrderByDescending(g => g.Max(e => e.Flag!.Rule.Severity)).ThenByDescending(g => g.Count()).ToList();
        var title = kinds.Count == 1
            ? $"{kinds[0].Key}: {kinds[0].Count()} in this window"
            : $"Hardware errors: {hardware.Count} in this window ({string.Join(", ", kinds.Take(3).Select(k => k.Key.ToLowerInvariant()))})";
        return new Finding(severity, title, EventSummary(hardware) + ".", HardwareFix(hardware), hardware.Max(e => e.TimeCreated));
    }

    /// <summary>Titles of the rules that mean "this PC lost the network".</summary>
    public static readonly HashSet<string> NetworkDropTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Wi-Fi disconnected", "Network cable link down", "No address from DHCP", "IP address conflict",
    };

    /// <summary>Repeated drops (Wi-Fi, cable link, DHCP) rolled into one finding, so "the internet keeps going" has an answer.</summary>
    private static Finding? NetworkDrops(IReadOnlyList<TriageEvent> events, int threshold = 5)
    {
        var drops = events.Where(e => e.Flag is { } f && NetworkDropTitles.Contains(f.Rule.DisplayTitle)).ToList();
        if (drops.Count < threshold) return null;
        var kinds = drops.GroupBy(e => e.Flag!.Rule.DisplayTitle).OrderByDescending(g => g.Count()).ToList();
        var top = kinds[0];
        var title = $"Network dropped {drops.Count} times ({string.Join(", ", kinds.Select(k => $"{k.Key.ToLowerInvariant()} x{k.Count()}"))})";
        var days = Math.Max(1, (drops.Max(e => e.TimeCreated) - drops.Min(e => e.TimeCreated)).TotalDays);
        var detail = EventSummary(drops) + $". About {drops.Count / days:0.#} a day over this window.";
        return new Finding(drops.Count >= 20 ? StatusColor.Red : StatusColor.Amber, title, detail, top.First().Flag!.Rule.Fix, drops.Max(e => e.TimeCreated));
    }

    /// <summary>The fix of the most severe hardware rule involved.</summary>
    private static string HardwareFix(IReadOnlyList<TriageEvent> events) =>
        events.OrderByDescending(e => e.Flag!.Rule.Severity).ThenByDescending(e => e.TimeCreated)
            .Select(e => e.Flag!.Rule.Fix).FirstOrDefault(f => !string.IsNullOrWhiteSpace(f))
        ?? "Update the BIOS, remove overclocks, and test RAM and storage.";

    /// <summary>"Corrected PCIe error x12 (last 2026-01-02 10:00; Realtek device 10EC:8168)".</summary>
    private static string EventSummary(IReadOnlyList<TriageEvent> events) =>
        string.Join(", ", events.GroupBy(e => e.Flag!.Rule.DisplayTitle)
            .OrderByDescending(g => g.Max(e => e.Flag!.Rule.Severity)).ThenByDescending(g => g.Count())
            .Select(g =>
            {
                var detail = g.Select(e => e.Flag!.Details).Where(d => !string.IsNullOrWhiteSpace(d))
                    .GroupBy(d => d!, StringComparer.OrdinalIgnoreCase).OrderByDescending(d => d.Count()).Select(d => d.Key).FirstOrDefault();
                return $"{g.Key} x{g.Count()} (last {T(g.Max(e => e.TimeCreated))}{(detail is null ? "" : "; " + detail)})";
            }));

    private static Finding? GpuTrouble(List<TriageEvent> gpuEvents, List<LiveDump> liveDumps, GpuInsight? gpu)
    {
        var errorLines = gpu?.VendorLogs.Where(f => !f.IsDump).Sum(f => f.ErrorCount) ?? 0;
        var vendorDumps = gpu?.VendorLogs.Count(f => f.IsDump) ?? 0;
        if (gpuEvents.Count == 0 && liveDumps.Count == 0 && errorLines == 0 && vendorDumps == 0) return null;

        var vendor = gpu?.PrimaryVendor ?? GpuVendor.Other;
        var parts = new List<string>();
        if (gpuEvents.Count > 0 || liveDumps.Count > 0) parts.Add(GpuSummary(gpuEvents, liveDumps));
        if (errorLines > 0)
        {
            var top = gpu!.VendorLogs.Where(f => !f.IsDump && f.ErrorCount > 0).OrderByDescending(f => f.ErrorCount).First();
            parts.Add($"{errorLines} error line(s) in {GpuVendors.Name(vendor)} logs (most in {top.FileName})");
        }
        if (vendorDumps > 0) parts.Add($"{vendorDumps} {GpuVendors.Name(vendor)} crash dump file(s)");

        var count = gpuEvents.Count + liveDumps.Count;
        var severity = count >= 5 ? StatusColor.Red : StatusColor.Amber;
        var adapter = gpu?.Adapters.FirstOrDefault(a => a.Vendor == vendor);
        var detail = string.Join("; ", parts) + "." + (adapter is null ? "" : $" Card: {adapter.Text}.");
        var last = gpuEvents.Select(e => e.TimeCreated).Concat(liveDumps.Select(d => d.Dump.Time)).DefaultIfEmpty().Max();
        return new Finding(severity, count > 0 ? $"Graphics driver problems: {count} in this window" : "Graphics driver errors in vendor logs",
            detail, GpuFix(vendor), last == default ? null : last);
    }

    private static Finding? DriverChange(CrashInsight? crashes, List<TriageEvent> gpuEvents, List<LiveDump> liveDumps)
    {
        var change = crashes?.Changes.Where(c => GpuVendors.MentionsGraphics(c.Product) || GpuVendors.MentionsGraphics(c.Message))
            .OrderByDescending(c => c.Time).FirstOrDefault();
        if (change is null) return null;
        var after = gpuEvents.Count(e => e.TimeCreated > change.Time) + liveDumps.Count(d => d.Dump.Time > change.Time);
        var before = gpuEvents.Count(e => e.TimeCreated <= change.Time) + liveDumps.Count(d => d.Dump.Time <= change.Time);
        if (after == 0) return null;
        return new Finding(StatusColor.Amber, $"Graphics problems after the driver changed on {T(change.Time)}",
            $"{change.Product}: {change.Message}. Graphics problems since: {after}; in the window before it: {before}.",
            before == 0 ? "The new driver is the prime suspect: roll it back (Device Manager > Display adapters > Roll Back Driver) or install the previous version cleanly, and see if the problems stop." : "The problems existed before the change too, so the driver update alone isn't the cause; still try a clean install of the recommended version.",
            change.Time);
    }

    private static string GpuSummary(IReadOnlyList<TriageEvent> events, IReadOnlyList<LiveDump> dumps)
    {
        var parts = events.GroupBy(e => e.Flag!.Rule.DisplayTitle)
            .Select(g => $"{g.Key} x{g.Count()} (last {T(g.Max(e => e.TimeCreated))})")
            .ToList();
        parts.AddRange(dumps.GroupBy(d => d.Dump.Stop.Name)
            .Select(g => $"live dump {g.Key} x{g.Count()} (last {T(g.Max(d => d.Dump.Time))})"));
        return string.Join(", ", parts);
    }

    public static string GpuFix(GpuVendor vendor) => vendor switch
    {
        GpuVendor.Amd => "Reset GPU tuning to default in AMD Software (Performance > Tuning), turn off any overclock or undervolt, then clean-install the recommended Adrenalin driver with the AMD Cleanup Utility. If it continues, check GPU temperatures and the PSU.",
        GpuVendor.Nvidia => "Remove GPU overclocks (MSI Afterburner etc.), clean-install the NVIDIA driver with DDU, and try the previous driver version if this one is new. If it continues, check GPU temperatures and the PSU.",
        GpuVendor.Intel => "Update the Intel graphics driver (Intel Driver & Support Assistant) and the BIOS.",
        _ => "Clean-install the graphics driver, remove GPU overclocks, and check GPU temperatures and the PSU.",
    };

    private static string T(DateTime t) => t.ToString("yyyy-MM-dd HH:mm");
}
