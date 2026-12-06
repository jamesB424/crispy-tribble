using EventTriage.Core.Analysis;
using EventTriage.Core.Crashes;
using EventTriage.Core.Export;
using EventTriage.Core.Gpu;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Tests;

public class Round3Tests
{
    private static readonly MachineInfo Machine = new() { ComputerName = "JIM_DESKTOP2", OsDescription = "Windows 11 Pro 26H2", OsBuild = "26300.9974" };
    private static readonly RuleEngine Engine = new(RuleSetLoader.LoadDefault());
    private static readonly DateTime Now = TestData.Now; // 2026-12-03 12:00

    private static TriageResult Analyze(CrashInsight? crashes = null, GpuInsight? gpu = null, params TriageEvent[] events) =>
        new TriageAnalyzer(Engine).Analyze(events, Machine, TimeWindow.OneDay, Now, isElevated: true, crashes: crashes, gpu: gpu);

    private static TriageEvent KernelPower41(DateTime at, string bugcheck = "0") =>
        TestData.Event("Microsoft-Windows-Kernel-Power", 41, level: EventLevelKind.Critical, time: at,
            xml: TestData.Xml("Microsoft-Windows-Kernel-Power", 41, [("BugcheckCode", bugcheck), ("BugcheckParameter1", "0x0"), ("PowerButtonTimestamp", "0")]));

    /// <summary>EventLog 6008 as Windows 11 writes it: time and date with invisible left-to-right marks.</summary>
    private static TriageEvent Unexpected6008(DateTime loggedAt, string time, string date) =>
        TestData.Event("EventLog", 6008, time: loggedAt,
            xml: TestData.Xml("EventLog", 6008, [(null, time), (null, date), (null, ""), (null, ""), (null, "12345"), (null, "")]));

    private static TriageEvent DisplayReset(DateTime at) =>
        TestData.Event("Display", 4101, level: EventLevelKind.Warning, time: at,
            xml: TestData.Xml("Display", 4101, [(null, "amdkmdag"), (null, "")]));

    private static TriageEvent LiveKernelEvent(DateTime at, string code) =>
        TestData.Event("Windows Error Reporting", 1001, log: "Application", level: EventLevelKind.Information, time: at,
            message: "Fault bucket LKD_0x141_Tdr:6_IMAGE_amdkmdag.sys, type 0\r\nEvent Name: LiveKernelEvent",
            xml: TestData.Xml("Windows Error Reporting", 1001,
                [(null, "LKD_0x141"), (null, "0"), (null, "LiveKernelEvent"), (null, "Not available"), (null, "0"), (null, code), (null, "ffffe784f9feb460"), (null, "0"), (null, "0")]));

    // ---- rules: data / notData / anyEventId ----

    [Fact]
    public void Kernel_power_41_splits_on_bugcheck_code()
    {
        var zero = Engine.Match(KernelPower41(Now, "0"))!;
        Assert.Equal("Unexpected restart (no blue screen)", zero.Rule.Title);
        Assert.StartsWith("Usually power", zero.Rule.Fix);
        Assert.DoesNotContain("If the bugcheck code is 0", zero.Rule.Fix);

        var bsod = Engine.Match(KernelPower41(Now, "159"))!;
        Assert.Equal("Unexpected restart after blue screen", bsod.Rule.Title);
        Assert.Equal("Stop code 0x0000009F", bsod.Details);
    }

    private static TriageEvent WuFailed(string title, string code = "0x80073D02") =>
        TestData.Event("Microsoft-Windows-WindowsUpdateClient", 20, time: Now,
            xml: TestData.Xml("Microsoft-Windows-WindowsUpdateClient", 20, [("errorCode", code), ("updateTitle", title), ("updateGuid", "{x}")]));

    [Fact]
    public void Store_app_update_failures_are_harmless_but_real_updates_still_flag()
    {
        var store = WuFailed("9WZDNCRFJBMP-MICROSOFT.WINDOWSSTORE");
        Assert.Null(Engine.Match(store));
        Assert.Contains("Store", Engine.MatchIgnore(store)!.Reason);

        var cu = WuFailed("2026-11 Cumulative Update for Windows 11 Version 26H2 (KB5070001)", "0x800F0922");
        Assert.Equal("Windows Update install failed", Engine.Match(cu)!.Rule.Title);
    }

    private static TriageEvent Scm7023(string service, string error) =>
        TestData.Event("Service Control Manager", 7023, time: Now,
            xml: TestData.Xml("Service Control Manager", 7023, [("param1", service), ("param2", error)]));

    [Fact]
    public void Shutdown_and_maps_service_noise_is_harmless()
    {
        Assert.Null(Engine.Match(Scm7023("Microsoft Usage and Quality Insights", "%%1115")));
        Assert.NotNull(Engine.MatchIgnore(Scm7023("Microsoft Usage and Quality Insights", "%%1115")));
        Assert.Null(Engine.Match(Scm7023("Downloaded Maps Manager", "%%50")));
        Assert.NotNull(Engine.MatchIgnore(Scm7023("Downloaded Maps Manager", "%%50")));
        Assert.Equal("Service terminated with error", Engine.Match(Scm7023("AMD Provisioning Packages Service", "%%1167"))!.Rule.Title);
    }

    [Fact]
    public void Amd_driver_errors_match_any_event_id_and_live_kernel_codes_are_decoded()
    {
        var amd = TestData.Event("amdkmdag", 4097, time: Now);
        Assert.Equal("AMD graphics driver error", Engine.Match(amd)!.Rule.Title);
        Assert.Equal("NVIDIA GPU reset", Engine.Match(TestData.Event("nvlddmkm", 153))!.Rule.Title);
        Assert.Equal("NVIDIA driver error", Engine.Match(TestData.Event("nvlddmkm", 0))!.Rule.Title);

        var lke = Engine.Match(LiveKernelEvent(Now, "141"))!;
        Assert.Equal("Code 141 (VIDEO_ENGINE_TIMEOUT_DETECTED)", lke.Details);
        Assert.Equal("Code 1a8 (VIDEO_DXGKRNL_BLACK_SCREEN_LIVEDUMP)", Engine.Match(LiveKernelEvent(Now, "1a8"))!.Details);
        Assert.Equal("Code 9999", Engine.Match(LiveKernelEvent(Now, "9999"))!.Details);
    }

    [Fact]
    public void Bad_data_pattern_is_a_rules_error()
    {
        var json = """{ "rules": [ { "source": "X", "eventIds": [1], "category": "C", "data": { "a": "(" } } ] }""";
        var ex = Assert.Throws<RuleSetException>(() => RuleSetLoader.Parse(json));
        Assert.Contains("not a valid regular expression", ex.Message);
        var any = """{ "rules": [ { "source": "X", "anyEventId": true, "category": "C" } ] }""";
        Assert.Single(RuleSetLoader.Parse(any).Rules);
    }

    [Fact]
    public void Positional_data_keys_and_missing_items()
    {
        var json = """{ "rules": [ { "source": "X", "eventIds": [1], "category": "C", "title": "Second is B", "data": { "#1": "^b$" } } ] }""";
        var engine = new RuleEngine(RuleSetLoader.Parse(json));
        Assert.NotNull(engine.Match(TestData.Event("X", 1, xml: TestData.Xml("X", 1, [(null, "a"), (null, "B")]))));
        Assert.Null(engine.Match(TestData.Event("X", 1, xml: TestData.Xml("X", 1, [(null, "a")]))));
    }

    // ---- findings ----

    [Fact]
    public void Pairs_6008_with_kernel_power_41_and_reads_the_shutdown_time()
    {
        var boot = new DateTime(2026, 12, 3, 11, 26, 6);
        var result = Analyze(null, null,
            KernelPower41(boot),
            Unexpected6008(boot.AddSeconds(7), "\u200e11:20:25 AM", "\u200e12/\u200e3/\u200e2026"));

        var f = Assert.Single(result.Findings);
        Assert.Equal(StatusColor.Red, f.Severity);
        Assert.Equal("Power loss or hard reset at 2026-12-03 11:20 (no blue screen)", f.Title);
        Assert.Contains("are the same restart", f.Detail);
        Assert.Contains("Power, not software", f.Fix);
        Assert.StartsWith("Top issues: Power loss or hard reset at 2026-12-03 11:20", result.TopIssuesLine);

        var text = TicketSummaryBuilder.Build(result);
        Assert.Contains("Findings:\n  [RED] Power loss or hard reset".Replace("\n", Environment.NewLine), text);
    }

    [Fact]
    public void Two_restarts_minutes_apart_are_one_incident()
    {
        var a = new DateTime(2026, 12, 3, 11, 26, 6);
        var b = new DateTime(2026, 12, 3, 11, 21, 47);
        var result = Analyze(null, null,
            KernelPower41(a), Unexpected6008(a.AddSeconds(7), "11:21:55 AM", "12/3/2026"),
            KernelPower41(b), Unexpected6008(b.AddSeconds(8), "11:20:25 AM", "12/3/2026"));
        var f = Assert.Single(result.Findings);
        Assert.Equal("2 power losses or hard resets at 2026-12-03 11:20 to 11:21 (no blue screen)", f.Title);
        Assert.Contains("went down 2 times", f.Detail);
        // The Kernel-Power and EventLog lines are explained by it, not listed again as "other" issues.
        Assert.All(result.Categories.SelectMany(c => c.Issues), i => Assert.True(PlainSummary.IsCoveredByFinding(result, i)));
    }

    [Fact]
    public void Restarts_hours_apart_give_two_findings()
    {
        var a = new DateTime(2026, 12, 3, 18, 26, 6);
        var b = new DateTime(2026, 12, 3, 11, 24, 0);
        var result = Analyze(null, null,
            KernelPower41(a), Unexpected6008(a.AddSeconds(7), "6:21:55 PM", "12/3/2026"),
            KernelPower41(b), Unexpected6008(b.AddSeconds(5), "11:20:25 AM", "12/3/2026"));
        Assert.Equal(2, result.Findings.Count(f => f.Title.StartsWith("Power loss")));
    }

    [Fact]
    public void Gpu_hang_before_a_hard_reset_changes_the_conclusion()
    {
        var boot = new DateTime(2026, 12, 3, 11, 26, 6);
        var gpu = new GpuInsight
        {
            AdaptersChecked = true,
            Adapters = [new GpuAdapter("AMD Radeon RX 7800 XT", "32.0.21025.1024", new DateTime(2026, 9, 15), 0, @"PCI\VEN_1002&DEV_747E")],
            LiveDumps = [new LiveDump(new CrashDumpInfo(@"C:\Windows\LiveKernelReports\WATCHDOG\WATCHDOG-20261203-1119.dmp", new DateTime(2026, 12, 3, 11, 19, 0), "Live kernel dump", 0x141, [0, 0, 0, 0], 1), "WATCHDOG")],
        };
        var result = Analyze(null, gpu,
            KernelPower41(boot),
            Unexpected6008(boot.AddSeconds(7), "11:20:25 AM", "12/3/2026"),
            DisplayReset(new DateTime(2026, 12, 3, 11, 18, 0)),
            LiveKernelEvent(new DateTime(2026, 12, 3, 11, 19, 30), "141"));

        var restart = result.Findings.First();
        Assert.Equal("Hard reset at 2026-12-03 11:20 right after the graphics driver hung (no blue screen)", restart.Title);
        Assert.Contains("Display driver reset x1", restart.Detail);
        Assert.Contains("live dump VIDEO_ENGINE_TIMEOUT_DETECTED x1", restart.Detail);
        Assert.Contains("AMD Software", restart.Fix);
        Assert.Contains("PSU", restart.Fix);

        Assert.Contains("AMD Radeon RX 7800 XT", restart.Detail);
        // The hang is the restart's cause, so it isn't repeated as its own finding or health card.
        Assert.DoesNotContain(result.Findings, f => f.Title.StartsWith("Graphics driver problems"));
        Assert.Single(result.Findings);
        Assert.Contains(result.Health, h => h.Name == "GPU hangs (live dumps)" && h.Status == StatusColor.Amber);
        Assert.DoesNotContain(PlainSummary.HealthToFix(result), h => h.Name == "GPU hangs (live dumps)");
        Assert.Contains(result.Health, h => h.Name == "GPU driver" && h.Status == StatusColor.Green);

        var text = TicketSummaryBuilder.Build(result);
        Assert.Contains("Graphics:", text);
        Assert.Contains(@"Live dump 2026-12-03 11:19:00  0x00000141 VIDEO_ENGINE_TIMEOUT_DETECTED  (WATCHDOG\WATCHDOG-20261203-1119.dmp)", text);
    }

    [Fact]
    public void Blue_screen_dump_wins_over_power_loss()
    {
        var boot = new DateTime(2026, 12, 3, 11, 26, 6);
        var crashes = new CrashInsight
        {
            DumpsChecked = true,
            Dumps = [new CrashDumpInfo(@"C:\Windows\Minidump\120326-1.dmp", new DateTime(2026, 12, 3, 11, 20, 30), "Small memory dump (minidump)", 0x133, [1, 0, 0, 0], 1)],
        };
        var result = Analyze(crashes, null, KernelPower41(boot, "307"), Unexpected6008(boot.AddSeconds(7), "11:20:25 AM", "12/3/2026"));
        var f = result.Findings.First();
        Assert.Equal("Blue screen DPC_WATCHDOG_VIOLATION (0x133) at 2026-12-03 11:20", f.Title);
        Assert.Contains("120326-1.dmp", f.Detail);
    }

    [Fact]
    public void Graphics_driver_change_before_the_problems_is_called_out()
    {
        var crashes = new CrashInsight
        {
            DumpsChecked = true,
            Changes =
            [
                new ReliabilityChange(new DateTime(2026, 12, 3, 9, 0, 0), "AMD Software: Adrenalin Edition", "MsiInstaller", "Installed"),
                new ReliabilityChange(new DateTime(2026, 12, 3, 9, 5, 0), "9WZDNCRFJ3PT-MICROSOFT.ZUNEMUSIC", "Microsoft-Windows-WindowsUpdateClient", "Update installed"),
            ],
        };
        var result = Analyze(crashes, null, DisplayReset(new DateTime(2026, 12, 3, 10, 0, 0)), DisplayReset(new DateTime(2026, 12, 3, 10, 30, 0)));
        var f = Assert.Single(result.Findings, x => x.Title.StartsWith("Graphics problems after the driver changed"));
        Assert.Contains("roll it back", f.Fix);
        Assert.Contains("since: 2; in the window before it: 0", f.Detail);
    }

    // ---- software changes, unmatched, GPU pieces ----

    [Fact]
    public void Store_app_updates_are_hidden_from_software_changes()
    {
        var crashes = new CrashInsight
        {
            DumpsChecked = true,
            Changes =
            [
                new ReliabilityChange(Now.AddHours(-1), "9WZDNCRFJ3PT-MICROSOFT.ZUNEMUSIC", "Microsoft-Windows-WindowsUpdateClient", "Update installed"),
                new ReliabilityChange(Now.AddHours(-1), "9NBLGGH4LS1F-Microsoft.StorePurchaseApp", "Microsoft-Windows-WindowsUpdateClient", "Update installed"),
                new ReliabilityChange(Now.AddHours(-2), "2026-11 Cumulative Update (KB5070001)", "Microsoft-Windows-WindowsUpdateClient", "Update installed"),
            ],
        };
        Assert.Equal(2, crashes.StoreAppChangeCount);
        var text = TicketSummaryBuilder.Build(Analyze(crashes));
        Assert.Contains("KB5070001", text);
        Assert.DoesNotContain("ZUNEMUSIC", text);
        Assert.Contains("(2 Microsoft Store app update(s) not shown)", text);
    }

    [Fact]
    public void Unmatched_events_are_listed_by_source_and_id()
    {
        var result = Analyze(null, null,
            TestData.Event("SideBySide", 33), TestData.Event("SideBySide", 33), TestData.Event("Contoso", 7, log: "Application"));
        Assert.Equal("SideBySide 33 x2, Contoso 7 x1", result.UnmatchedSummary());
        Assert.Contains("not matching a known rule: 3 (SideBySide 33 x2, Contoso 7 x1)", TicketSummaryBuilder.Build(result));
    }

    [Theory]
    [InlineData("2026-12-03 11:19:58.123 [ERROR] Driver timeout detected (TDR)", true, "2026-12-03 11:19:58")]
    [InlineData("[12/03/2026 11:19:58] KMD: GPU hang recovered", true, "2026-12-03 11:19:58")]
    [InlineData("12/3/2026 11:19:58 AM Install failed with 0x80070005", true, "2026-12-03 11:19:58")]
    [InlineData("2026-12-03 11:19:58 Checking for errors: 0 errors found", false, null)]
    [InlineData("2026-12-03 11:19:58 Install succeeded", false, null)]
    [InlineData("Loaded profile 'Default'", false, null)]
    [InlineData("#7(D)[2026-12-04 12:32:44,412]{000015FC}<NvpWatchdog>      Wait for 4 handles. Timeout = 4294967295", false, "2026-12-04 12:32:44")]
    [InlineData("#3(W)[2026-12-04 12:32:44,694]{0000163C}<NvcRegistryStora> Failed to initialize RegistryStorage with status 2", false, "2026-12-04 12:32:44")]
    [InlineData("#2(E)[2026-12-04 12:32:44,694]{0000163C}<NvcDisplay> Failed to start display session", true, "2026-12-04 12:32:44")]
    [InlineData("[07:32:44.273 2026/12/04]ERROR! [nvtopps::WorkerManager::initialize]: Failed to initialize a worker", true, "2026-12-04 07:32:44")]
    [InlineData("2026-12-04 07:32:44 [WARN] retrying after timeout", false, "2026-12-04 07:32:44")]
    public void Vendor_log_lines(string line, bool isError, string? time)
    {
        Assert.Equal(isError, VendorLogScanner.LooksLikeError(line));
        if (time is not null) Assert.Equal(DateTime.Parse(time, System.Globalization.CultureInfo.InvariantCulture), VendorLogScanner.ParseTimestamp(line));
    }

    [Fact]
    public void Vendor_log_scan_keeps_recent_errors_and_dates_continuation_lines()
    {
        var since = new DateTime(2026, 12, 3, 0, 0, 0);
        string[] lines =
        [
            "2026-12-02 10:00:00 ERROR old error from yesterday",
            "2026-12-03 11:19:58 KMD reset begin",
            "   exception in amdkmdag.sys",
            "2026-12-03 11:20:00 fatal: display not responding",
            "no timestamp error line",
        ];
        var (count, samples) = VendorLogScanner.Scan(lines, since, fileInWindow: false);
        Assert.Equal(3, count); // continuation line inherits 11:19:58; the undated line after it too
        Assert.Equal("exception in amdkmdag.sys", samples[0].Text);
        Assert.Equal(new DateTime(2026, 12, 3, 11, 19, 58), samples[0].Time);
        Assert.DoesNotContain(samples, s => s.Text.Contains("old error"));
    }

    [Fact]
    public void Gpu_driver_checks()
    {
        var now = new DateTime(2026, 12, 3);
        Assert.Equal(GpuVendor.Amd, new GpuAdapter("AMD Radeon RX 7800 XT", null, null, 0, null).Vendor);
        Assert.Equal(GpuVendor.Nvidia, new GpuAdapter("Display", null, null, 0, @"PCI\VEN_10DE&DEV_2684").Vendor);
        Assert.Equal(StatusColor.Red, GpuEvaluator.Driver(new GpuAdapter("NVIDIA GeForce RTX 4090", "32.0.15.6094", now.AddDays(-30), 43, null), now).Status);
        var old = GpuEvaluator.Driver(new GpuAdapter("AMD Radeon RX 6600", "31.0.12027.9001", now.AddDays(-500), 0, null), now);
        Assert.Equal(StatusColor.Amber, old.Status);
        Assert.Contains("Adrenalin", old.Fix);
        Assert.Equal(StatusColor.Amber, GpuEvaluator.Driver(new GpuAdapter("Microsoft Basic Display Adapter", null, null, 0, null), now).Status);
        // Seen on the CI runner: inbox/VM drivers are dated 2006 and shouldn't be called old.
        Assert.Equal(StatusColor.Green, GpuEvaluator.Driver(new GpuAdapter("Microsoft Hyper-V Video", "10.0.26100.1150", new DateTime(2006, 6, 21), 0, null), now).Status);
        Assert.Equal(StatusColor.Green, GpuEvaluator.LiveDumps(new GpuInsight()).Status);
        Assert.True(StopCodes.IsGraphics(0x141));
        Assert.False(StopCodes.IsGraphics(0x144));
        Assert.Equal("VIDEO_MINIPORT_BLACK_SCREEN_LIVEDUMP", StopCodes.Lookup(0x1B8).Name);
    }

    [Fact]
    public void Json_and_html_include_findings_and_gpu()
    {
        var gpu = new GpuInsight
        {
            AdaptersChecked = true,
            Adapters = [new GpuAdapter("AMD Radeon RX 7800 XT", "32.0.21025.1024", new DateTime(2026, 9, 15), 0, null)],
            VendorLogs = [new VendorLogFile(GpuVendor.Amd, @"C:\ProgramData\AMD\Logs\kmd.log", Now.AddHours(-1), 1000, 4, [new VendorLogLine(Now.AddHours(-1), "2026-12-03 11:00:00 ERROR TDR")])],
        };
        // Vendor log lines alone aren't a finding; with a driver reset they back it up.
        Assert.DoesNotContain(Analyze(null, gpu).Findings, f => f.Title.Contains("Graphics"));
        var result = Analyze(null, gpu, DisplayReset(Now.AddHours(-1)));
        var json = System.Text.Json.JsonDocument.Parse(JsonReportBuilder.Build(result, false)).RootElement;
        Assert.Equal("Amd", json.GetProperty("gpu").GetProperty("adapters")[0].GetProperty("vendor").GetString());
        Assert.Equal(4, json.GetProperty("gpu").GetProperty("vendorFiles")[0].GetProperty("errorLines").GetInt32());
        Assert.Equal("Graphics driver problems: 1 in this window", json.GetProperty("findings")[0].GetProperty("title").GetString());
        Assert.Contains("4 error line(s) in AMD logs", json.GetProperty("findings")[0].GetProperty("detail").GetString());
        var html = HtmlReportBuilder.Build(result);
        Assert.Contains("<h2>What's wrong and what to do</h2>", html);
        Assert.Contains("<summary>Graphics", html);
        Assert.Contains("kmd.log", html);
    }
}
