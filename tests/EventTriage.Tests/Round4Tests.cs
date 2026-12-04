using EventTriage.Core.Analysis;
using EventTriage.Core.Crashes;
using EventTriage.Core.Gpu;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Tests;

public class Round4Tests
{
    private static readonly MachineInfo Machine = new() { ComputerName = "JIM_DESKTOP2", OsDescription = "Windows 11 Pro 26H2", OsBuild = "26300.9974" };
    private static readonly RuleEngine Engine = new(RuleSetLoader.LoadDefault());
    private static readonly DateTime Now = TestData.Now;

    private static TriageResult Analyze(CrashInsight? crashes = null, GpuInsight? gpu = null, params TriageEvent[] events) =>
        new TriageAnalyzer(Engine).Analyze(events, Machine, TimeWindow.OneDay, Now, isElevated: true, crashes: crashes, gpu: gpu);

    private static TriageEvent KernelPower41(DateTime at, string bugcheck = "0") =>
        TestData.Event("Microsoft-Windows-Kernel-Power", 41, level: EventLevelKind.Critical, time: at,
            xml: TestData.Xml("Microsoft-Windows-Kernel-Power", 41, [("BugcheckCode", bugcheck), ("BugcheckParameter1", "0x0"), ("PowerButtonTimestamp", "0")]));

    // ---- hardware errors ----

    private static TriageEvent Whea17(DateTime at) =>
        TestData.Event("Microsoft-Windows-WHEA-Logger", 17, level: EventLevelKind.Warning, time: at,
            message: "A corrected hardware error has occurred.\r\n\r\nComponent: PCI Express Endpoint\r\nError Source: Advanced Error Reporting (PCI Express)\r\n\r\nPrimary Bus:Device:Function: 0x2:0x0:0x0\r\nSecondary Bus:Device:Function: 0x0:0x0:0x0\r\nPrimary Device Name:PCI\\VEN_10EC&DEV_C822&SUBSYS_85F7103C&REV_00\r\nSecondary Device Name:",
            xml: TestData.Xml("Microsoft-Windows-WHEA-Logger", 17, [("ErrorSource", "4"), ("ErrorType", "4")]));

    private static TriageEvent Whea19(DateTime at) =>
        TestData.Event("Microsoft-Windows-WHEA-Logger", 19, level: EventLevelKind.Warning, time: at,
            message: "A corrected hardware error has occurred.\r\n\r\nReported by component: Processor Core\r\nError Source: Corrected Machine Check\r\nError Type: Cache Hierarchy Error\r\nProcessor APIC ID: 4",
            xml: TestData.Xml("Microsoft-Windows-WHEA-Logger", 19, [("ErrorSource", "1"), ("ApicId", "4")]));

    private static TriageEvent Whea18(DateTime at) =>
        TestData.Event("Microsoft-Windows-WHEA-Logger", 18, level: EventLevelKind.Error, time: at,
            message: "A fatal hardware error has occurred.\r\n\r\nReported by component: Processor Core\r\nError Source: Machine Check Exception\r\nError Type: Bus/Interconnect Error\r\nProcessor APIC ID: 0",
            xml: TestData.Xml("Microsoft-Windows-WHEA-Logger", 18, [("ErrorSource", "3")]));

    [Fact]
    public void Whea_events_are_split_and_name_the_component()
    {
        var pcie = Engine.Match(Whea17(Now))!;
        Assert.Equal("Corrected PCIe error", pcie.Rule.Title);
        Assert.Equal("Realtek device 10EC:C822 (PCI Express Endpoint)", pcie.Details);

        var cpu = Engine.Match(Whea19(Now))!;
        Assert.Equal("Corrected CPU error", cpu.Rule.Title);
        Assert.Equal("Processor Core, Cache Hierarchy Error", cpu.Details);

        Assert.Equal("Fatal hardware error", Engine.Match(Whea18(Now))!.Rule.Title);
        Assert.Equal("Hardware error", Engine.Match(TestData.Event("Microsoft-Windows-WHEA-Logger", 1, level: EventLevelKind.Error, time: Now))!.Rule.Title);
    }

    [Fact]
    public void Memory_test_and_disk_failure_prediction_are_critical()
    {
        var mem = TestData.Event("Microsoft-Windows-MemoryDiagnostics-Results", 1102, level: EventLevelKind.Error, time: Now);
        Assert.Equal(RuleSeverity.Critical, Engine.Match(mem)!.Rule.Severity);
        var memOk = TestData.Event("Microsoft-Windows-MemoryDiagnostics-Results", 1102, level: EventLevelKind.Information, time: Now);
        Assert.Null(Engine.Match(memOk));

        var disk = TestData.Event("disk", 52, level: EventLevelKind.Warning, time: Now,
            xml: TestData.Xml("disk", 52, [(null, "\\Device\\Harddisk0\\DR0")]));
        var m = Engine.Match(disk)!;
        Assert.Equal("Disk predicts it will fail", m.Rule.Title);
        Assert.Equal("Device \\Device\\Harddisk0\\DR0", m.Details);

        Assert.Equal("Intel RST controller timeout", Engine.Match(TestData.Event("iaStorAC", 9, level: EventLevelKind.Error, time: Now))!.Rule.Title);
        Assert.Equal("CPU slowed by firmware", Engine.Match(TestData.Event("Microsoft-Windows-Kernel-Processor-Power", 37, level: EventLevelKind.Warning, time: Now))!.Rule.Title);
    }

    [Fact]
    public void Hard_reset_after_cpu_errors_blames_the_hardware()
    {
        var at = Now.AddHours(-3);
        var result = Analyze(null, null, KernelPower41(at.AddMinutes(1)), Whea19(at.AddMinutes(-20)), Whea19(at.AddMinutes(-5)));

        var restart = result.Findings[0];
        Assert.Equal(StatusColor.Red, restart.Severity);
        Assert.StartsWith("Hard reset at", restart.Title);
        Assert.Contains("after hardware errors", restart.Title);
        Assert.Contains("Corrected CPU error x2", restart.Detail);
        Assert.Contains("overclocks", restart.Fix);

        var hw = Assert.Single(result.Findings, f => f.Title.StartsWith("Corrected CPU error"));
        Assert.Equal("Corrected CPU error: 2 in this window", hw.Title);
        Assert.Equal(StatusColor.Amber, hw.Severity);
    }

    [Fact]
    public void Blue_screen_after_fatal_hardware_error_starts_with_the_hardware_fix()
    {
        var at = Now.AddHours(-2);
        var result = Analyze(null, null, KernelPower41(at, "292"), Whea18(at.AddMinutes(-1)));
        var restart = result.Findings[0];
        Assert.Contains("WHEA_UNCORRECTABLE_ERROR", restart.Title);
        Assert.Contains("Fatal hardware error x1", restart.Detail);
        Assert.StartsWith("Hardware errors came first", restart.Fix);
        Assert.Contains(result.Findings, f => f.Title.StartsWith("Fatal hardware error") && f.Severity == StatusColor.Red);
    }

    [Fact]
    public void Power_loss_without_hardware_errors_is_unchanged()
    {
        var result = Analyze(null, null, KernelPower41(Now.AddHours(-1)), Whea19(Now.AddHours(-5)));
        Assert.StartsWith("Power loss or hard reset", result.Findings[0].Title);
    }

    // ---- detail template ----

    [Theory]
    [InlineData("Error Type", "Cache Hierarchy Error")]
    [InlineData("Component", "Processor Core")]
    [InlineData("Type", "Cache Hierarchy Error")]
    [InlineData("Device Name", null)]
    public void Message_values_are_found_by_label_suffix(string label, string? expected)
    {
        const string msg = "A corrected hardware error has occurred.\r\nReported by component: Processor Core\r\nError Type: Cache Hierarchy Error";
        Assert.Equal(expected, DetailTemplate.MessageValue(msg, label));
    }

    [Fact]
    public void Missing_named_data_falls_back_to_the_message_label()
    {
        var data = EventDataParser.Parse(TestData.Xml("x", 1, [("Other", "1")]));
        Assert.Equal("Dropbox took 5.2 s", DetailTemplate.Render("{FriendlyName} took {TotalTime|ms}", data, "File Name : Dropbox.exe\r\n Friendly Name : Dropbox\r\n Total Time : 5203ms"));
    }

    [Theory]
    [InlineData("950", "950 ms")]
    [InlineData("5203", "5.2 s")]
    [InlineData("5203ms", "5.2 s")]
    [InlineData("183400", "183 s")]
    public void Milliseconds_format(string raw, string expected) => Assert.Equal(expected, DetailTemplate.Milliseconds(raw));

    // ---- app crash detail ----

    private static TriageEvent AppError(string app, string module, string code = "0xc0000005", DateTime? at = null, string version = "120.0.1") =>
        TestData.Event("Application Error", 1000, log: "Application", time: at ?? Now,
            xml: TestData.Xml("Application Error", 1000,
                [(null, app), (null, version), (null, "65a0b1c2"), (null, module), (null, "31.0.15.5222"), (null, "65a0b1c2"), (null, code), (null, "0x1234"), (null, "0x1f0"),
                 (null, "0x01da"), (null, $"C:\\Program Files\\App\\{app}"), (null, $"C:\\Windows\\System32\\{module}"), (null, "guid"), (null, ""), (null, "")]));

    private static TriageEvent AppHang(string app) =>
        TestData.Event("Application Hang", 1002, log: "Application", time: Now,
            xml: TestData.Xml("Application Hang", 1002, [(null, app), (null, "1.0"), (null, "1a2b"), (null, "0"), (null, "0"), (null, $"C:\\Apps\\{app}")]));

    [Fact]
    public void App_crashes_group_by_program_and_module_and_name_the_driver()
    {
        var result = Analyze(null, null,
            AppError("chrome.exe", "nvwgf2umx.dll", at: Now.AddHours(-1)), AppError("chrome.exe", "nvwgf2umx.dll", at: Now.AddHours(-2)),
            AppError("chrome.exe", "nvwgf2umx.dll"), AppError("chrome.exe", "ntdll.dll", "0xc0000374"),
            AppHang("chrome.exe"), AppError("notepad.exe", "notepad.exe"));

        var chrome = result.AppCrashes[0];
        Assert.Equal("chrome.exe", chrome.App);
        Assert.Equal(4, chrome.Crashes);
        Assert.Equal(1, chrome.Hangs);
        Assert.Equal("nvwgf2umx.dll", chrome.TopModule!.Name);
        Assert.Equal("NVIDIA graphics driver", chrome.TopModule.Kind);
        Assert.Contains("0xC0000005 (access violation)", chrome.Exceptions);
        Assert.Contains("0xC0000374 (heap corruption)", chrome.Exceptions);
        Assert.Equal("the app itself", result.AppCrashes[1].TopModule!.Kind);

        var finding = Assert.Single(result.Findings, f => f.Title.StartsWith("chrome.exe"));
        Assert.Equal("chrome.exe 4 crashes and 1 hang, 3 in nvwgf2umx.dll", finding.Title);
        Assert.Equal(StatusColor.Amber, finding.Severity);
        Assert.Contains("graphics driver", finding.Fix);
        Assert.DoesNotContain(result.Findings, f => f.Title.StartsWith("notepad.exe"));

        Assert.Contains("App crashes and hangs", EventTriage.Core.Export.TicketSummaryBuilder.Build(result));
        Assert.Contains("nvwgf2umx.dll", EventTriage.Core.Export.HtmlReportBuilder.Build(result));
        Assert.Contains("\"appCrashes\"", EventTriage.Core.Export.JsonReportBuilder.Build(result));
    }

    [Theory]
    [InlineData("RTSSHooks64.dll", "overlay or capture tool hook")]
    [InlineData("umppc19105.dll", "security product hook")]
    [InlineData("KERNELBASE.dll", "Windows component")]
    [InlineData("atidxx64.dll", "AMD graphics driver")]
    [InlineData("coreclr.dll", ".NET runtime")]
    [InlineData("MSVCP140.dll", "Visual C++ runtime")]
    [InlineData("SomeAddin.dll", "third-party DLL loaded into the app")]
    public void Module_kinds(string module, string kind) => Assert.Equal(kind, AppCrashAnalyzer.ModuleKind(module, "outlook.exe"));

    [Fact]
    public void Dotnet_runtime_crash_is_read_from_the_message()
    {
        var e = TestData.Event(".NET Runtime", 1026, log: "Application", time: Now,
            message: "Application: Tool.exe\r\nFramework Version: v4.0.30319\r\nDescription: The process was terminated due to an unhandled exception.\r\nException Info: System.IO.FileNotFoundException\r\n   at Tool.Main()");
        Assert.Equal("Tool.exe: System.IO.FileNotFoundException", Engine.Match(e)!.Details);
        var g = Assert.Single(AppCrashAnalyzer.Build([e]));
        Assert.Equal(".NET exception", g.TopModule!.Kind);
        Assert.Contains(".NET", AppCrashAnalyzer.Fix(g));
    }

    // ---- network ----

    private static TriageEvent WifiDrop(DateTime at, string reason) =>
        TestData.Event("Microsoft-Windows-WLAN-AutoConfig", 8003, log: "Microsoft-Windows-WLAN-AutoConfig/Operational", level: EventLevelKind.Information, time: at,
            xml: TestData.Xml("Microsoft-Windows-WLAN-AutoConfig", 8003, [("InterfaceGuid", "{x}"), ("InterfaceDescription", "Intel(R) Wi-Fi 6E AX211"), ("ConnectionMode", "Automatic"),
                ("ProfileName", "Home"), ("SSID", "Home"), ("BSSType", "Infrastructure"), ("Reason", reason), ("ConnectionId", "0x5"), ("ReasonCode", "0x1")]));

    [Fact]
    public void Wifi_drops_are_flagged_but_user_and_sleep_disconnects_are_not()
    {
        var drop = Engine.Match(WifiDrop(Now, "The network connection was lost."))!;
        Assert.Equal("Wi-Fi disconnected", drop.Rule.Title);
        Assert.Equal("Home: The network connection was lost.", drop.Details);
        Assert.Null(Engine.Match(WifiDrop(Now, "The network is disconnected by the user.")));
        Assert.Null(Engine.Match(WifiDrop(Now, "The network is disconnected because the system is going to sleep.")));
    }

    [Fact]
    public void Repeated_drops_become_one_network_finding()
    {
        var events = Enumerable.Range(1, 6).Select(i => WifiDrop(Now.AddHours(-i * 3), "The network connection was lost."))
            .Append(TestData.Event("e1iexpress", 27, level: EventLevelKind.Warning, time: Now.AddHours(-2))).ToArray();
        var result = Analyze(null, null, events);
        var f = Assert.Single(result.Findings, x => x.Title.StartsWith("Network dropped"));
        Assert.Equal("Network dropped 7 times (wi-fi disconnected x6, network cable link down x1)", f.Title);
        Assert.Equal(StatusColor.Amber, f.Severity);
        Assert.Contains("Wi-Fi driver", f.Fix);
    }

    [Fact]
    public void Domain_and_dhcp_rules_match()
    {
        Assert.Equal(RuleSeverity.High, Engine.Match(TestData.Event("NETLOGON", 3210, time: Now))!.Rule.Severity);
        Assert.Equal("Couldn't reach a domain controller", Engine.Match(TestData.Event("NETLOGON", 5719, time: Now))!.Rule.Title);
        Assert.Equal("No address from DHCP", Engine.Match(TestData.Event("Microsoft-Windows-Dhcp-Client", 1001, level: EventLevelKind.Warning, time: Now))!.Rule.Title);
        Assert.Equal("IP address conflict", Engine.Match(TestData.Event("Tcpip", 4199, time: Now))!.Rule.Title);
        Assert.Equal("Kerberos ticket rejected (wrong server)", Engine.Match(TestData.Event("Microsoft-Windows-Security-Kerberos", 4, time: Now))!.Rule.Title);
        Assert.Equal("Clock was off by more than 5 seconds", Engine.Match(TestData.Event("Microsoft-Windows-Time-Service", 50, level: EventLevelKind.Warning, time: Now))!.Rule.Title);
    }

    // ---- slow boot ----

    private const string PerfLog = "Microsoft-Windows-Diagnostics-Performance/Operational";

    private static TriageEvent Boot(DateTime at, long total, long main, long post) =>
        TestData.Event("Microsoft-Windows-Diagnostics-Performance", 100, log: PerfLog, level: EventLevelKind.Critical, time: at,
            xml: TestData.Xml("Microsoft-Windows-Diagnostics-Performance", 100, [("BootTsVersion", "2"), ("BootTime", total.ToString()), ("MainPathBootTime", main.ToString()), ("BootPostBootTime", post.ToString()), ("BootIsDegradation", "true")]));

    private static TriageEvent Culprit(int id, DateTime at, string file, string name, long degradation) =>
        TestData.Event("Microsoft-Windows-Diagnostics-Performance", id, log: PerfLog, level: EventLevelKind.Warning, time: at,
            xml: TestData.Xml("Microsoft-Windows-Diagnostics-Performance", id, [("Name", file), ("FriendlyName", name), ("Version", "1.0"), ("TotalTime", (degradation + 2000).ToString()), ("DegradationTime", degradation.ToString())]));

    [Fact]
    public void Only_boots_over_two_minutes_are_flagged()
    {
        Assert.Null(Engine.Match(Boot(Now, 45_000, 20_000, 25_000)));
        Assert.Null(Engine.Match(Boot(Now, 119_999, 60_000, 59_999)));
        var slow = Engine.Match(Boot(Now, 183_400, 41_000, 142_400))!;
        Assert.Equal("Slow startup", slow.Rule.Title);
        Assert.Equal("Boot 183 s: desktop after 41.0 s, usable 142 s later", slow.Details);
        Assert.NotNull(Engine.Match(Boot(Now, 1_200_000, 600_000, 600_000)));
    }

    [Fact]
    public void Slow_boot_finding_names_the_culprits()
    {
        var at = Now.AddHours(-5);
        var result = Analyze(null, null, Boot(at, 183_400, 41_000, 142_400),
            Culprit(101, at, "Dropbox.exe", "Dropbox", 12_300), Culprit(103, at, "SomeAgent", "Some Agent Service", 31_000), Culprit(102, at, "oldvpn.sys", "Old VPN Driver", 900));

        var f = Assert.Single(result.Findings, x => x.Title.StartsWith("Slow startup"));
        Assert.Equal("Slow startup: 1 boot(s) over 2 minutes, latest 183 s", f.Title);
        Assert.Contains("startup apps and services are the place to look", f.Detail);
        Assert.Contains("Slowed by: Some Agent Service (service, up to +31.0 s), Dropbox (startup app, up to +12.3 s), Old VPN Driver (driver, up to +900 ms).", f.Detail);
        Assert.StartsWith("Start with Some Agent Service:", f.Fix);
        Assert.Equal(StatusColor.Amber, f.Severity);
    }

    // ---- timeline ----

    [Fact]
    public void Timeline_markers_are_kept_out_of_the_issue_counts()
    {
        var boot = TestData.Event("Microsoft-Windows-Kernel-General", 12, level: EventLevelKind.Information, time: Now.AddHours(-6));
        var update = TestData.Event("Microsoft-Windows-WindowsUpdateClient", 19, level: EventLevelKind.Information, time: Now.AddHours(-7),
            xml: TestData.Xml("Microsoft-Windows-WindowsUpdateClient", 19, [("updateTitle", "2026-11 Cumulative Update for Windows 11 (KB5070001)"), ("updateGuid", "{x}")]));
        var store = TestData.Event("Microsoft-Windows-WindowsUpdateClient", 19, level: EventLevelKind.Information, time: Now.AddHours(-7),
            xml: TestData.Xml("Microsoft-Windows-WindowsUpdateClient", 19, [("updateTitle", "9WZDNCRFJBMP-MICROSOFT.WINDOWSSTORE"), ("updateGuid", "{x}")]));
        var driver = TestData.Event("Microsoft-Windows-UserPnp", 20001, level: EventLevelKind.Information, time: Now.AddHours(-8),
            message: "Driver Management concluded the process to install driver nv_dispi.inf_amd64_0123/32.0.15.6094 for Device Instance ID PCI\\VEN_10DE&DEV_2684&SUBSYS_16F310DE&REV_A1\\4&2B2F5C1&0&0008 with the following status: 0x0.");
        var restartBy = TestData.Event("User32", 1074, level: EventLevelKind.Information, time: Now.AddHours(-6.1),
            xml: TestData.Xml("User32", 1074, [("param1", "C:\\Windows\\system32\\winlogon.exe (JIM_DESKTOP2)"), ("param2", "JIM_DESKTOP2"), ("param3", "Operating System: Upgrade (Planned)"),
                ("param4", "0x80020003"), ("param5", "restart"), ("param6", ""), ("param7", "JIM_DESKTOP2\\Jim")]));
        var crash = KernelPower41(Now.AddHours(-2));

        var result = Analyze(null, null, boot, update, store, driver, restartBy, crash);

        Assert.Single(result.Events); // only the Kernel-Power 41
        var kinds = result.Timeline.Select(t => t.Kind).ToList();
        Assert.Equal(["Unexpected restart", "Boot", "Restart requested", "Update installed", "Driver installed"], kinds);
        Assert.Equal("Restart requested by JIM_DESKTOP2\\Jim via winlogon.exe: Operating System: Upgrade (Planned)", result.Timeline[2].Text);
        Assert.Equal("nv_dispi.inf_amd64_0123/32.0.15.6094 for PCI\\VEN_10DE&DEV_2684", result.Timeline[4].Text);
        Assert.Equal(StatusColor.Red, result.Timeline[0].Status);

        Assert.Contains("Timeline (newest first):", EventTriage.Core.Export.TicketSummaryBuilder.Build(result));
        Assert.Contains("<h2>Timeline</h2>", EventTriage.Core.Export.HtmlReportBuilder.Build(result));
        Assert.Contains("\"timeline\"", EventTriage.Core.Export.JsonReportBuilder.Build(result));
    }

    [Fact]
    public void Repeats_fold_into_one_line()
    {
        var events = Enumerable.Range(0, 4).Select(i => Whea19(Now.AddMinutes(-10 * i))).ToArray();
        var result = Analyze(null, null, events);
        var line = Assert.Single(result.Timeline);
        Assert.Equal("Hardware", line.Kind);
        Assert.Equal(4, line.Count);
        Assert.Equal($"x4 until {Now:HH:mm}", line.CountText);
    }

    [Fact]
    public void Marker_query_asks_by_provider()
    {
        var xml = EventTriage.Core.Queries.EventQueryBuilder.BuildStructuredQuery("System", TimeSpan.FromHours(24), [1, 2], [41], TimelineMarkers.SystemConditions);
        Assert.Contains("Provider[@Name=&apos;User32&apos;] and (EventID=1074)", xml);
        Assert.Contains("Provider[@Name=&apos;Microsoft-Windows-Kernel-General&apos;] and (EventID=12 or EventID=13)", xml);
        System.Xml.Linq.XDocument.Parse(xml);
    }

    // ---- multi-PC ----

    private static FleetRow Row(string name, params TriageEvent[] events) =>
        new(name, new TriageAnalyzer(Engine).Analyze(events, new MachineInfo { ComputerName = name, OsDescription = "Windows 11 Pro", OsBuild = "26100", Uptime = TimeSpan.FromHours(30) },
            TimeWindow.OneDay, Now, isElevated: true), null, TimeSpan.FromSeconds(12));

    [Fact]
    public void Fleet_table_sorts_worst_first_and_failed_last()
    {
        var rows = new[]
        {
            Row("PC-GREEN"),
            new FleetRow("PC-OFFLINE", null, "Could not connect to PC-OFFLINE: The RPC server is unavailable.", TimeSpan.FromSeconds(20)),
            Row("PC-RED", KernelPower41(Now.AddHours(-1))),
            Row("PC-AMBER", TestData.Event("DNS Client", 1014, level: EventLevelKind.Warning, time: Now)),
        };
        var sorted = FleetReport.Sort(rows);
        Assert.Equal(["PC-RED", "PC-AMBER", "PC-GREEN", "PC-OFFLINE"], sorted.Select(r => r.Computer));
        Assert.StartsWith("Power loss or hard reset", sorted[0].Headline);
        Assert.Equal(StatusColor.Red, FleetReport.Overall(rows));
        Assert.Equal("4 computer(s): 1 red, 1 amber, 1 green, 1 failed", FleetReport.Counts(rows));

        var text = FleetReport.Text(rows, TimeWindow.OneDay, Now);
        Assert.Contains("RED     PC-RED", text);
        Assert.Contains("FAILED  PC-OFFLINE", text);
        Assert.Contains("RPC server is unavailable", text);

        var html = FleetReport.Html(rows, TimeWindow.OneDay, Now, new Dictionary<string, string> { ["PC-RED"] = "reports/PC-RED.html" });
        Assert.Contains("<a href=\"reports/PC-RED.html\">PC-RED</a>", html);
        Assert.Contains("class=\"badge Failed\"", html);

        var csv = FleetReport.Csv(rows);
        Assert.StartsWith("Computer,Status,Headline", csv);
        Assert.Contains("\"PC-OFFLINE\",\"Failed\"", csv);

        using var json = System.Text.Json.JsonDocument.Parse(FleetReport.Json(rows, TimeWindow.OneDay, Now));
        Assert.Equal("Red", json.RootElement.GetProperty("overall").GetString());
        Assert.Equal(4, json.RootElement.GetProperty("computers").GetArrayLength());
    }

    [Fact]
    public void Failed_scans_make_a_green_fleet_amber_and_all_failed_is_no_status()
    {
        var failed = new FleetRow("X", null, "nope", TimeSpan.Zero);
        Assert.Equal(StatusColor.Amber, FleetReport.Overall([Row("A"), failed]));
        Assert.Null(FleetReport.Overall([failed]));
    }

    [Fact]
    public void Computer_lists_accept_lines_commas_and_comments()
    {
        var names = FleetReport.ParseComputerList("PC01, PC02\r\n# office\n\\\\PC03\n\nPC01;pc04 # laptop\n");
        Assert.Equal(["PC01", "PC02", "PC03", "pc04"], names);
    }

    [Fact]
    public void Cli_parses_fleet_options()
    {
        var o = EventTriage.Core.Cli.CliOptions.Parse(["--computers", "PC01,PC02", "--ad-group", "Workstations", "--parallel", "8", "--reports-dir", "out", "-f", "html"], out var error)!;
        Assert.Null(error);
        Assert.True(o.IsFleet);
        Assert.Equal(["PC01", "PC02"], o.Computers);
        Assert.Equal("Workstations", o.AdGroup);
        Assert.Equal(8, o.Parallel);
        Assert.Equal("out", o.ReportsDir);

        Assert.Null(EventTriage.Core.Cli.CliOptions.Parse(["--computers", "A", "--computer", "B"], out error));
        Assert.Contains("not both", error);
        Assert.Null(EventTriage.Core.Cli.CliOptions.Parse(["--parallel", "0", "--computers", "A"], out _));
        Assert.Null(EventTriage.Core.Cli.CliOptions.Parse(["--computers", "A", "--baseline", "b.json"], out _));
    }
}
