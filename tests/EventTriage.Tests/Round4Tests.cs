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
}
