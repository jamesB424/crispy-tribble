using EventTriage.Core.Analysis;
using EventTriage.Core.Crashes;
using EventTriage.Core.Export;
using EventTriage.Core.Gpu;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Tests;

/// <summary>Cases from JIM_DESKTOP2's 1.6.0 report (RX 7900 XTX, two hard resets after one GPU hang).</summary>
public class Round9Tests
{
    private static readonly MachineInfo Machine = new() { ComputerName = "JIM_DESKTOP2", OsDescription = "Windows 11 Pro 26H2", OsBuild = "26300.9974" };
    private static readonly RuleEngine Engine = new(RuleSetLoader.LoadDefault());
    private static readonly DateTime Now = new(2026, 12, 6, 9, 0, 40);

    private static TriageResult Analyze(GpuInsight? gpu, params TriageEvent[] events) =>
        new TriageAnalyzer(Engine).Analyze(events, Machine, TimeWindow.SevenDays, Now, isElevated: true, gpu: gpu);

    private static TriageEvent KernelPower41(DateTime at) =>
        TestData.Event("Microsoft-Windows-Kernel-Power", 41, level: EventLevelKind.Critical, time: at,
            xml: TestData.Xml("Microsoft-Windows-Kernel-Power", 41, [("BugcheckCode", "0"), ("BugcheckParameter1", "0x0"), ("PowerButtonTimestamp", "0")]));

    private static TriageEvent Unexpected6008(DateTime loggedAt, string time) =>
        TestData.Event("EventLog", 6008, time: loggedAt,
            xml: TestData.Xml("EventLog", 6008, [(null, time), (null, "\u200e12/\u200e3/\u200e2026"), (null, ""), (null, ""), (null, "12345"), (null, "")]));

    private static GpuInsight Rx7900(params VendorLogFile[] logs) => new()
    {
        AdaptersChecked = true,
        Adapters = [new GpuAdapter("AMD Radeon RX 7900 XTX", "32.0.32029.2010", new DateTime(2026, 11, 17), 0, @"PCI\VEN_1002&DEV_744C")],
        LiveDumps = [new LiveDump(new CrashDumpInfo(@"C:\WINDOWS\LiveKernelReports\WATCHDOG\WATCHDOG-20261203-1820.dmp", new DateTime(2026, 12, 3, 18, 20, 56), "Live kernel dump", 0x193, [0, 0, 0, 0], 1), "WATCHDOG")],
        VendorLogs = logs,
    };

    private static TriageEvent[] JimsRestarts() =>
    [
        KernelPower41(new DateTime(2026, 12, 3, 18, 26, 6)), Unexpected6008(new DateTime(2026, 12, 3, 18, 26, 13), "6:21:55 PM"),
        KernelPower41(new DateTime(2026, 12, 3, 18, 21, 47)), Unexpected6008(new DateTime(2026, 12, 3, 18, 21, 55), "6:20:25 PM"),
    ];

    [Fact]
    public void One_gpu_hang_and_two_resets_make_one_finding()
    {
        var result = Analyze(Rx7900(), JimsRestarts());

        var f = Assert.Single(result.Findings);
        Assert.Equal("2 hard resets at 2026-12-03 18:20 to 18:21 right after the graphics driver hung (no blue screen)", f.Title);
        Assert.Contains("live dump VIDEO_DXGKRNL_LIVEDUMP x1", f.Detail);
        Assert.Contains("AMD Radeon RX 7900 XTX", f.Detail);
        Assert.Contains("AMD Software", f.Fix);

        // No separate GPU hang card: the finding explains it.
        Assert.Empty(PlainSummary.HealthToFix(result));
        Assert.Contains(result.Health, h => h.Name == GpuEvaluator.LiveDumpsName && h.Status == StatusColor.Amber);
        Assert.All(PlainSummary.OtherIssues(result), i => Assert.True(PlainSummary.IsCoveredByFinding(result, i)));
        Assert.StartsWith("From the last 7 days: 1 problem with a suggested fix.", PlainSummary.Sentence(result));

        var html = HtmlReportBuilder.Build(result);
        Assert.Contains("Explained above: GPU hangs (live dumps)", html);
    }

    [Fact]
    public void A_gpu_hang_on_its_own_still_gets_a_finding()
    {
        var result = Analyze(Rx7900());
        var f = Assert.Single(result.Findings);
        Assert.StartsWith("Graphics driver problems: 1", f.Title);
        Assert.Empty(PlainSummary.HealthToFix(result));
    }

    [Fact]
    public void A_gpu_hang_days_away_from_a_reset_is_its_own_finding()
    {
        var result = Analyze(Rx7900(), KernelPower41(new DateTime(2026, 12, 5, 10, 0, 0)));
        Assert.Contains(result.Findings, f => f.Title.StartsWith("Graphics driver problems"));
        Assert.Contains(result.Findings, f => f.Title.StartsWith("Unexpected restart") || f.Title.StartsWith("Power loss"));
    }

    [Theory]
    [InlineData(@"C:\AMD", @"C:\AMD\Chipset_Software\Logs\setupapi.dev.log", true)]
    [InlineData(@"C:\AMD", @"C:\AMD\Chipset_Software\Logs\AMD_Chipset_Software_Install.log", true)]
    [InlineData(@"C:\AMD", @"C:\AMD\Chipset_Software\Logs\Device_ID.log", true)]
    [InlineData(@"C:\ProgramData\AMD", @"C:\ProgramData\AMD\setupapi.dev.log", true)]
    [InlineData(@"C:\ProgramData\NVIDIA Corporation", @"C:\ProgramData\NVIDIA Corporation\nvtopps\nvtopps.log", true)]
    [InlineData(@"C:\Users\jim\AppData\Local\AMD", @"C:\Users\jim\AppData\Local\AMD\DxCache\x.log", true)]
    [InlineData(@"C:\Users\jim\AppData\Local\AMD", @"C:\Users\jim\AppData\Local\AMD\CN\gmdb.log", false)]
    [InlineData(@"C:\ProgramData\AMD", @"C:\ProgramData\AMD\PPC\amdlog.txt", false)]
    public void Chipset_installer_logs_are_not_graphics_logs(string root, string path, bool skipped) =>
        Assert.Equal(skipped, VendorLogFilter.IsSkipped(root, path));

    [Fact]
    public void Firewall_config_read_failures_at_boot_are_hidden()
    {
        var e = TestData.Event("Microsoft-Windows-Windows Firewall With Advanced Security", 2042,
            message: "Config Read Failed\r\nConfig: 18\r\nError: Access is denied.");
        Assert.Null(Engine.Match(e));
        Assert.NotNull(Engine.MatchIgnore(e));
    }

    [Theory]
    [InlineData(8193, "Volume Shadow Copy Service error: Unexpected error calling routine CoCreateInstance. hr = 0x8007045b, A system shutdown is in progress.")]
    [InlineData(13, "Volume Shadow Copy Service information: The COM Server with CLSID {4e14fba2-2e22-11d1-9964-00c04fbbb345} and name CEventSystem cannot be started. [0x8007045b, A system shutdown is in progress.]")]
    public void Vss_errors_during_shutdown_are_hidden(int id, string message)
    {
        var e = TestData.Event("VSS", id, log: "Application", message: message);
        Assert.Null(Engine.Match(e));
        Assert.NotNull(Engine.MatchIgnore(e));
    }

    [Fact]
    public void Other_vss_errors_still_show()
    {
        var e = TestData.Event("VSS", 8193, log: "Application", message: "Volume Shadow Copy Service error: Unexpected error calling routine RegOpenKeyExW. hr = 0x80070005, Access is denied.");
        Assert.Null(Engine.MatchIgnore(e));
    }

    [Fact]
    public void Widgets_dcom_and_restore_point_cleanup_are_hidden()
    {
        var widgets = TestData.Event("DistributedCOM", 10001,
            message: "Unable to start a DCOM Server: {740FE937-01F7-4482-AA62-C83F0AD3D6D0} as Unavailable/Unavailable. The error:\r\n\"2147958016\"\r\nHappened while starting this command:\r\n\"C:\\Program Files\\WindowsApps\\Microsoft.WidgetsPlatformRuntime_1.6.19.0_x64__8wekyb3d8bbwe\\WidgetService\\WidgetService.exe\" -RegisterProcessAsComServer -Embedding");
        Assert.Null(Engine.Match(widgets));
        Assert.NotNull(Engine.MatchIgnore(widgets));

        var otherDcom = TestData.Event("DistributedCOM", 10001, message: "Unable to start a DCOM Server: {X}. Happened while starting this command: C:\\Contoso\\agent.exe");
        Assert.Null(Engine.MatchIgnore(otherDcom));

        var volsnap = TestData.Event("volsnap", 36, message: "The shadow copies of volume C: were aborted because the shadow copy storage could not grow due to a user imposed limit.");
        Assert.Null(Engine.Match(volsnap));
        Assert.NotNull(Engine.MatchIgnore(volsnap));
    }

    [Fact]
    public void History_only_compares_scans_over_the_same_time_range()
    {
        // The app scans the last 24 hours on start; a 7-day scan right after includes last week's reset.
        EventTriage.Core.History.HistoryEntry H(int minutesAgo, string window, StatusColor s, int problems) =>
            new(Now.AddMinutes(-minutesAgo), window, s, problems, 10, 1);
        List<EventTriage.Core.History.HistoryEntry> history = [H(2, "Last 24 hours", StatusColor.Amber, 2), H(0, "Last 7 days", StatusColor.Red, 3)];
        Assert.Equal(EventTriage.Core.History.Trend.None, EventTriage.Core.History.ScanHistory.TrendOf(history));
        Assert.Equal("First scan over this time range", EventTriage.Core.History.ScanHistory.Describe(history));

        history.Insert(0, H(15, "Last 7 days", StatusColor.Red, 6));
        Assert.Equal(EventTriage.Core.History.Trend.Better, EventTriage.Core.History.ScanHistory.TrendOf(history));
        Assert.Equal("Better than the last scan over last 7 days", EventTriage.Core.History.ScanHistory.Describe(history));
    }
}
