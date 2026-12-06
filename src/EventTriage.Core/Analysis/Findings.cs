using System.Globalization;
using EventTriage.Core.Crashes;
using EventTriage.Core.Gpu;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Core.Analysis;

/// <summary>A conclusion drawn from several sources at once ("power loss at 18:20, GPU hung just before").</summary>
/// <param name="EventTimes">When the events it explains were logged, so the list of logged issues can say "explained above".</param>
/// <param name="CoversHealth">Names of health checks it already explains, so they don't get a card of their own.</param>
public sealed record Finding(StatusColor Severity, string Title, string Detail, string? Fix, DateTime? Time = null,
    IReadOnlyList<DateTime>? EventTimes = null, IReadOnlyList<string>? CoversHealth = null);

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

    /// <summary>Restarts this close together are one incident (a PC that hung, was reset, and hung again while starting).</summary>
    public static readonly TimeSpan SameIncident = TimeSpan.FromMinutes(15);

    public static IReadOnlyList<Finding> Build(IReadOnlyList<TriageEvent> events, CrashInsight? crashes, GpuInsight? gpu, int maxRestarts = 5,
        IReadOnlyList<TriageEvent>? hidden = null, IReadOnlyList<EventTriage.Core.Health.HealthCheck>? health = null)
    {
        var findings = new List<Finding>();
        var gpuEvents = events.Where(IsGpuEvent).OrderBy(e => e.TimeCreated).ToList();
        var liveDumps = gpu?.GraphicsLiveDumps.ToList() ?? [];
        var hardware = events.Where(IsHardwareEvent).OrderBy(e => e.TimeCreated).ToList();

        var incidents = Incidents(Restarts(events)).Take(maxRestarts).ToList();
        foreach (var incident in incidents)
            findings.Add(DescribeIncident(incident, crashes, gpuEvents, liveDumps, gpu, hardware));

        if (HardwareTrouble(hardware) is { } hw) findings.Add(hw);
        if (NetworkDrops(events) is { } net) findings.Add(net);
        if (SlowBoot(events, hidden ?? []) is { } boot) findings.Add(boot);
        if (SecurityAgentTrouble(events, health ?? []) is { } av) findings.Add(av);

        if (GpuTrouble(gpuEvents, liveDumps, gpu, incidents) is { } trouble) findings.Add(trouble);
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

    /// <summary>
    /// Restarts grouped into incidents: each one within <see cref="SameIncident"/> of the one before, oldest first
    /// inside an incident, newest incident first.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<Restart>> Incidents(IReadOnlyList<Restart> restarts)
    {
        var result = new List<IReadOnlyList<Restart>>();
        List<Restart>? current = null;
        foreach (var r in restarts.OrderBy(r => r.When))
        {
            if (current is not null && r.When - current[^1].When <= SameIncident)
            {
                current.Add(r);
                continue;
            }
            current = [r];
            result.Add(current);
        }
        result.Reverse();
        return result;
    }

    /// <summary>The graphics evidence window of an incident: the hour before its first restart up to its last.</summary>
    private static bool InIncident(DateTime t, IReadOnlyList<Restart> incident) =>
        t >= incident[0].When - GpuLookback && t <= incident[^1].When.AddMinutes(1);

    private static Finding DescribeIncident(IReadOnlyList<Restart> incident, CrashInsight? crashes, List<TriageEvent> gpuEvents, List<LiveDump> liveDumps, GpuInsight? gpu,
        List<TriageEvent> hardware)
    {
        var first = incident[0].When;
        var last = incident[^1].When;
        var dumps = incident.Select(r => crashes?.Dumps.Where(d => (d.Time - r.When).Duration() <= TimeSpan.FromMinutes(15)).OrderBy(d => (d.Time - r.When).Duration()).FirstOrDefault())
            .ToList();
        var codes = incident.Select((r, i) => dumps[i]?.BugcheckCode ?? r.Bugcheck).ToList();
        var blueIndex = codes.FindIndex(c => c is > 0);
        var blueScreen = blueIndex >= 0;

        var gpuBefore = gpuEvents.Where(e => InIncident(e.TimeCreated, incident)).ToList();
        var dumpsBefore = liveDumps.Where(d => InIncident(d.Dump.Time, incident)).ToList();
        var gpuRelated = gpuBefore.Count > 0 || dumpsBefore.Count > 0 || codes.Any(c => c is uint v && StopCodes.IsGraphics(v));
        var hwBefore = hardware.Where(e => InIncident(e.TimeCreated, incident)).ToList();

        var detail = new List<string>();
        if (incident.Count > 1)
            detail.Add($"The PC went down {incident.Count} times in {Span(first, last, minutesOnly: true)}, so this is one incident.");
        foreach (var r in incident)
        {
            var pieces = new List<string>();
            if (r.KernelPower is not null) pieces.Add($"Kernel-Power 41 at {T(r.KernelPower.TimeCreated)} (bugcheck {(r.Bugcheck is uint b ? (b == 0 ? "0" : $"0x{b:X}") : "unknown")})");
            if (r.Unexpected is not null) pieces.Add(r.ShutdownTime is DateTime st ? $"EventLog 6008 'previous shutdown at {T(st)} was unexpected'" : "EventLog 6008 'previous shutdown was unexpected'");
            if (pieces.Count > 0) detail.Add(string.Join(" and ", pieces) + (pieces.Count > 1 ? " are the same restart." : "."));
        }
        foreach (var dump in dumps.Where(d => d is not null).Distinct())
            detail.Add($"Crash dump {dump!.FileName}: {dump.StopText}. {dump.Stop.Meaning}");
        var before = incident.Count > 1 ? "in the hour before and during it" : "in the hour before";
        if (gpuBefore.Count > 0 || dumpsBefore.Count > 0)
        {
            var card = gpu?.Adapters.FirstOrDefault(a => a.Vendor == (gpu.PrimaryVendor));
            detail.Add($"Graphics trouble {before}: " + GpuSummary(gpuBefore, dumpsBefore) + "." + (card is null ? "" : $" Card: {card.Text}."));
        }
        if (hwBefore.Count > 0)
            detail.Add($"Hardware errors {before}: " + EventSummary(hwBefore) + ".");

        var many = incident.Count > 1;
        var when = many ? Span(first, last) : T(first);
        string title, fix;
        var vendor = gpu?.PrimaryVendor ?? GpuVendor.Other;
        if (blueScreen)
        {
            var code = codes[blueIndex]!.Value;
            var stop = StopCodes.Lookup(code);
            title = many
                ? $"{incident.Count} restarts at {when}, with blue screen {stop.Name} (0x{code:X})"
                : $"Blue screen {stop.Name} (0x{code:X}) at {when}";
            fix = stop.Fix;
            if (hwBefore.Count > 0 && !gpuRelated)
                fix = $"Hardware errors came first, so start there: {HardwareFix(hwBefore)} Then: {fix}";
        }
        else if (gpuRelated)
        {
            title = many
                ? $"{incident.Count} hard resets at {when} right after the graphics driver hung (no blue screen)"
                : $"Hard reset at {when} right after the graphics driver hung (no blue screen)";
            fix = GpuFix(vendor) + " A hard reset during a GPU hang also points at the power supply: check the PSU and its PCIe cables, especially if it happens in games.";
        }
        else if (hwBefore.Count > 0)
        {
            title = many
                ? $"{incident.Count} hard resets at {when} after hardware errors (no blue screen)"
                : $"Hard reset at {when} after hardware errors (no blue screen)";
            fix = HardwareFix(hwBefore) + " If it keeps happening, also check the PSU: unstable power shows up as hardware errors too.";
        }
        else
        {
            title = many ? $"{incident.Count} power losses or hard resets at {when} (no blue screen)" : $"Power loss or hard reset at {when} (no blue screen)";
            fix = "Power, not software: check the PSU and UPS, power cables and wall socket, CPU/GPU temperatures, and whether someone held the power button. A PC that froze completely and was reset looks the same.";
            if (incident.All(r => r.Bugcheck is null))
            {
                title = incident.All(r => r.KernelPower is null)
                    ? (many ? $"{incident.Count} unexpected shutdowns at {when}" : $"Unexpected shutdown at {when}")
                    : (many ? $"{incident.Count} unexpected restarts at {when} (cause not recorded)" : $"Unexpected restart at {when} (cause not recorded)");
                fix = "No blue screen or crash dump was found for it, so treat it as a power problem first: " + fix;
            }
        }

        var eventTimes = incident.SelectMany(r => new[] { r.KernelPower, r.Unexpected }).Where(e => e is not null).Select(e => e!.TimeCreated)
            .Concat(gpuBefore.Select(e => e.TimeCreated)).ToList();
        IReadOnlyList<string>? covers = dumpsBefore.Count > 0 ? [GpuEvaluator.LiveDumpsName] : null;
        return new Finding(StatusColor.Red, title, string.Join(" ", detail), fix, last, eventTimes, covers);
    }

    /// <summary>"2026-12-03 18:20 to 18:21", or with the second date when it's another day.</summary>
    private static string Span(DateTime first, DateTime last, bool minutesOnly = false)
    {
        if (minutesOnly)
        {
            var minutes = Math.Max(1, (int)Math.Ceiling((last - first).TotalMinutes));
            return minutes == 1 ? "about a minute" : $"{minutes} minutes";
        }
        return first.Date == last.Date ? $"{T(first)} to {last:HH:mm}" : $"{T(first)} to {T(last)}";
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

    public const string BootCategory = "Slow boot / logon";

    /// <summary>Milliseconds from a Diagnostics-Performance field ("93412" or "93412ms"), or null.</summary>
    public static long? PerfMs(TriageEvent e, string key)
    {
        var v = DetailTemplate.Field(EventDataParser.Parse(e.Xml), e.Message, key)?.Trim();
        if (v is null) return null;
        if (v.EndsWith("ms", StringComparison.OrdinalIgnoreCase)) v = v[..^2].Trim();
        return long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms) ? ms : null;
    }

    /// <summary>A culprit has to cost at least this much to be worth a finding when the boot itself wasn't slow.</summary>
    public const long SignificantDelayMs = 10_000;

    private sealed record Culprit(string File, string? Friendly, TriageRule Rule, int Count, long Worst)
    {
        public string Label => string.IsNullOrWhiteSpace(Friendly) || Friendly.Equals(File, StringComparison.OrdinalIgnoreCase) ? File : $"{Friendly} ({File})";
        public string? Security => KnownSoftware.SecurityProductOfProcess(File);
        public bool IsWindows => KnownSoftware.IsWindowsProcess(File);
    }

    /// <summary>
    /// Slow startups with what slowed them: the apps, drivers, services and policies that Windows itself measured
    /// as taking longer than usual, worst first. Without a slow boot (over 2 minutes), only culprits that cost
    /// 10 seconds or more make a finding, so a normal boot with a few slower-than-usual apps stays quiet.
    /// </summary>
    private static Finding? SlowBoot(IReadOnlyList<TriageEvent> events, IReadOnlyList<TriageEvent> hidden)
    {
        bool IsPerf(TriageEvent e) => SourceName.Normalize(e.ProviderName) == SourceName.Normalize("Diagnostics-Performance");
        var slowBoots = events.Where(e => e.EventId == 100 && e.Flag?.Rule.Category == BootCategory).OrderByDescending(e => e.TimeCreated).ToList();
        var anyBoot = events.Concat(hidden).Where(e => e.EventId == 100 && IsPerf(e)).OrderByDescending(e => e.TimeCreated).FirstOrDefault();
        var culpritEvents = events.Where(e => e.Flag?.Rule.Category == BootCategory && e.EventId is >= 101 and <= 110).ToList();

        var culprits = culpritEvents
            .Select(e =>
            {
                var data = EventDataParser.Parse(e.Xml);
                var file = DetailTemplate.Field(data, e.Message, "Name") ?? DetailTemplate.Field(data, e.Message, "FriendlyName") ?? e.Flag!.Rule.DisplayTitle;
                return (Event: e, File: file.Trim(), Friendly: DetailTemplate.Field(data, e.Message, "FriendlyName")?.Trim(), Ms: PerfMs(e, "DegradationTime") ?? 0);
            })
            .GroupBy(c => c.File, StringComparer.OrdinalIgnoreCase)
            .Select(g => new Culprit(g.First().File, g.Select(c => c.Friendly).FirstOrDefault(f => !string.IsNullOrWhiteSpace(f)),
                g.First().Event.Flag!.Rule, g.Count(), g.Max(c => c.Ms)))
            .OrderByDescending(c => c.Worst).ThenByDescending(c => c.Count)
            .ToList();
        var significant = culprits.Where(c => c.Worst >= SignificantDelayMs).ToList();
        if (slowBoots.Count == 0 && significant.Count == 0) return null;

        string title;
        var severity = StatusColor.Amber;
        var detail = new List<string>();
        if (slowBoots.Count > 0)
        {
            var last = slowBoots[0];
            var total = PerfMs(last, "BootTime");
            var main = PerfMs(last, "MainPathBootTime");
            var post = PerfMs(last, "BootPostBootTime");
            var avg = slowBoots.Select(b => PerfMs(b, "BootTime")).Where(v => v is not null).Select(v => v!.Value).DefaultIfEmpty().Average();
            title = $"Slow startup: {slowBoots.Count} boot(s) over 2 minutes, latest {Ms(total)}";
            detail.Add($"Latest on {T(last.TimeCreated)}: {Ms(total)} in total, desktop after {Ms(main)}, usable {Ms(post)} after that." +
                       (slowBoots.Count > 1 ? $" Average of the slow boots: {Ms((long)avg)}." : ""));
            if (post is long p && main is long m && p > m)
                detail.Add("Most of it is after the desktop appears, so startup apps and services are the place to look.");
            else if (main is not null)
                detail.Add("Most of it is before the desktop appears: drivers, services, Group Policy and the disk.");
            if (total >= 300_000) severity = StatusColor.Red;
        }
        else
        {
            var bootMs = anyBoot is null ? null : PerfMs(anyBoot, "BootTime");
            title = $"Slow to start: {string.Join(", ", significant.Take(2).Select(c => c.File))}" + (bootMs is long b ? $" (boot took {Ms(b)})" : "");
            if (bootMs is long b2) detail.Add($"The whole boot took {Ms(b2)}, but these started much slower than usual on it.");
        }

        var shown = (slowBoots.Count > 0 ? culprits : significant).Take(5).ToList();
        if (shown.Count > 0)
            detail.Add("Slowest: " + string.Join(", ", shown.Select(c => $"{c.Label} +{Ms(c.Worst)}{(c.Count > 1 ? $" ({c.Count} boots)" : "")}")) + ".");
        // Windows' own processes (svchost, explorer, LogonUI) wait on something else; point at the first one that isn't.
        var target = shown.FirstOrDefault(c => !c.IsWindows);
        if (shown.Count > 0 && shown.All(c => c.IsWindows))
            detail.Add("They're all parts of Windows, which are usually waiting on something else: the disk, a security agent, or a slow service.");

        var fix = target is null
            ? (slowBoots.FirstOrDefault()?.Flag!.Rule.Fix ?? "Check the disk (SMART, free space), update storage and chipset drivers, and look at which services start automatically.")
            : target.Security is { } product
                ? $"{target.File} is {product}'s agent. Security agents start early and check everything that starts after them, so don't disable it: update it, and ask the vendor (or check its console) about slow startup. Then look at the next ones on the list."
                : $"Start with {target.Label}: " + CulpritFix(target) + " Then check the disk: a hard drive or a failing SSD makes every boot slow.";
        var time = slowBoots.Count > 0 ? slowBoots[0].TimeCreated : culpritEvents.Max(c => c.TimeCreated);
        return new Finding(severity, title, string.Join(" ", detail), fix, time);
    }

    private static string CulpritFix(Culprit c) => c.Rule.DisplayTitle switch
    {
        "App slowed startup" => "if it isn't needed at sign-in, turn it off in Task Manager > Startup apps (or set its service to Automatic (Delayed Start)); otherwise update it.",
        _ => c.Rule.Fix ?? "update or remove the software it belongs to.",
    };

    private static string Ms(long? ms) => ms is long v ? DetailTemplate.Milliseconds(v.ToString(CultureInfo.InvariantCulture))! : "unknown";

    /// <summary>
    /// Antivirus/EDR services that keep crashing, and whether another security product is running alongside.
    /// Two agents hooking the same files and processes is a classic cause of crashes, slow boots and hangs.
    /// </summary>
    private static Finding? SecurityAgentTrouble(IReadOnlyList<TriageEvent> events, IReadOnlyList<EventTriage.Core.Health.HealthCheck> health)
    {
        var crashes = events
            .Where(e => e.EventId is 7031 or 7034 && SourceName.Normalize(e.DisplaySource) == SourceName.Normalize("Service Control Manager"))
            .Select(e =>
            {
                var data = EventDataParser.Parse(e.Xml);
                var name = data.Get("param1") ?? (data.Ordered.Count > 0 ? data.Ordered[0] : null);
                return (Event: e, Service: name, Product: KnownSoftware.SecurityProductOfService(name));
            })
            .Where(x => x.Product is not null)
            .ToList();
        if (crashes.Count == 0) return null;

        var products = crashes.GroupBy(c => c.Product!).OrderByDescending(g => g.Count()).ToList();
        var others = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in products.Skip(1)) others.Add(p.Key);
        // The Antivirus health check names the product Security Center sees as active ("Sentinel Agent on").
        var av = health.FirstOrDefault(h => h.Name == "Antivirus")?.Value;
        var activeProduct = KnownSoftware.SecurityProductOfService(av) ?? KnownSoftware.SecurityProductOfProcess(av?.Split(' ')[0]);
        if (activeProduct is not null && !products.Any(p => p.Key == activeProduct)) others.Add(activeProduct);

        var top = products[0];
        var total = crashes.Count;
        var crashText = string.Join(", ", products.Select(g => $"{g.First().Service} x{g.Count()}"));
        var clash = others.Count > 0;
        var title = clash
            ? $"{top.Key} keeps crashing alongside {string.Join(" and ", others)}"
            : $"{top.Key} keeps crashing";
        if (total < 2 && !clash) return null; // one crash of one agent: the service failures list covers it
        var detail = $"Security agent services crashed {total} time(s): {crashText} (last {T(crashes.Max(c => c.Event.TimeCreated))})." +
                     (clash ? " Two security products on one PC can clash: each scans and hooks the other's files and processes." : "");
        var fix = top.Key == "Microsoft Defender for Endpoint" && clash
            ? "Make sure only one product is the active antivirus: with another AV in charge, Defender should be in passive mode (Defender for Endpoint onboarding sets this; check 'Get-MpComputerStatus' AMRunningMode). Add each product's recommended exclusions for the other, update both agents, and if it keeps crashing, open a ticket with the vendors with the crash times."
            : clash
                ? "Check that only one product is the active antivirus, add each vendor's recommended exclusions for the other, and update both agents. If crashes continue, send the crash times to the vendors."
                : "Update the agent, check its console for errors on this PC, and reinstall it if it keeps crashing.";
        return new Finding(StatusColor.Amber, title, detail, fix, crashes.Max(c => c.Event.TimeCreated));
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

    private static Finding? GpuTrouble(List<TriageEvent> gpuEvents, List<LiveDump> liveDumps, GpuInsight? gpu, IReadOnlyList<IReadOnlyList<Restart>> incidents)
    {
        var errorLines = gpu?.VendorLogs.Where(f => !f.IsDump).Sum(f => f.ErrorCount) ?? 0;
        var vendorDumps = gpu?.VendorLogs.Count(f => f.IsDump) ?? 0;
        // Vendor log lines on their own aren't a finding: the logs are chatty and undocumented, so they only
        // back up real trouble (driver resets, live dumps, vendor crash dumps). They're still listed under Graphics.
        if (gpuEvents.Count == 0 && liveDumps.Count == 0 && vendorDumps == 0) return null;
        // Graphics trouble that a restart finding already explains (the hang right before a hard reset) would
        // only repeat it, so this finding is for hangs and resets that happened on their own.
        bool Explained(DateTime t) => incidents.Any(i => InIncident(t, i));
        if (vendorDumps == 0 && gpuEvents.All(e => Explained(e.TimeCreated)) && liveDumps.All(d => Explained(d.Dump.Time))) return null;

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
            detail, GpuFix(vendor), last == default ? null : last, gpuEvents.Select(e => e.TimeCreated).ToList(),
            liveDumps.Count > 0 ? [GpuEvaluator.LiveDumpsName] : null);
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
