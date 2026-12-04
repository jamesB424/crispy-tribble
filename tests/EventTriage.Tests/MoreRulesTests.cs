using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Tests;

public class MoreRulesTests
{
    private static readonly RuleEngine Engine = new(RuleSetLoader.LoadDefault());

    [Theory]
    [InlineData("Microsoft-Windows-WindowsUpdateClient", 20, "System", null, "Windows Update")]
    [InlineData("Display", 4101, "System", null, "Display / drivers")]
    [InlineData("nvlddmkm", 153, "System", null, "Display / drivers")]
    [InlineData("Windows Error Reporting", 1001, "Application", "Fault bucket LKD_0x141_Tdr:6_IMAGE_nvlddmkm.sys, type 0 Event Name: LiveKernelEvent", "Display / drivers")]
    [InlineData("Microsoft-Windows-CertificateServicesClient-AutoEnrollment", 13, "Application", null, "Certificates / TLS")]
    [InlineData("Schannel", 36870, "System", null, "Certificates / TLS")]
    [InlineData("Microsoft-Windows-Time-Service", 36, "System", null, "Time sync")]
    [InlineData("Microsoft-Windows-Time-Service", 129, "System", null, "Time sync")]
    public void New_rules_match(string provider, int id, string log, string? message, string category)
    {
        var match = Engine.Match(TestData.Event(provider, id, log, message: message ?? "Test message"));
        Assert.Equal(category, match?.Category);
    }

    [Fact]
    public void Ordinary_wer_report_is_not_a_live_kernel_event()
    {
        Assert.Null(Engine.Match(TestData.Event("Windows Error Reporting", 1001, "Application", message: "Event Name: APPCRASH")));
    }

    [Fact]
    public void Office_crash_gets_specific_rule_and_other_apps_get_generic()
    {
        var outlook = TestData.Xml("Application Error", 1000, [(null, "OUTLOOK.EXE"), (null, "16"), (null, "0"), (null, "olmapi32.dll"), (null, "16"), (null, "0"), (null, "c0000005")]);
        var notepad = TestData.Xml("Application Error", 1000, [(null, "notepad.exe"), (null, "10"), (null, "0"), (null, "ntdll.dll"), (null, "10"), (null, "0"), (null, "c0000005")]);
        Assert.Equal("Office app crash", Engine.Match(TestData.Event("Application Error", 1000, "Application", message: "Faulting application name: OUTLOOK.EXE", xml: outlook))!.Title);
        Assert.Equal("Application crash", Engine.Match(TestData.Event("Application Error", 1000, "Application", message: "Faulting application name: notepad.exe", xml: notepad))!.Title);
    }

    [Fact]
    public void Windows_update_details_show_update_and_readable_error()
    {
        var xml = TestData.Xml("Microsoft-Windows-WindowsUpdateClient", 20,
            [("errorCode", "0x80070643"), ("updateTitle", "2026-11 Cumulative Update for Windows 11 (KB5099999)"), ("updateGuid", "{x}")]);
        var match = Engine.Match(TestData.Event("Microsoft-Windows-WindowsUpdateClient", 20, xml: xml));
        Assert.StartsWith("2026-11 Cumulative Update for Windows 11 (KB5099999): error 1603", match!.Details);
    }

    [Fact]
    public void Every_rule_has_a_fix()
    {
        Assert.All(Engine.RuleSet.Rules, r => Assert.False(string.IsNullOrWhiteSpace(r.Fix), r.DisplayTitle));
    }

    [Fact]
    public void Fix_appears_in_ticket_summary_and_can_be_left_out()
    {
        var analyzer = new EventTriage.Core.Analysis.TriageAnalyzer(Engine);
        var result = analyzer.Analyze([TestData.Event("disk", 7)], new MachineInfo { ComputerName = "PC" }, TimeWindow.OneDay, TestData.Now);
        Assert.Contains("      Fix: Back up the data now.", EventTriage.Core.Export.TicketSummaryBuilder.Build(result));
        Assert.DoesNotContain("Fix:", EventTriage.Core.Export.TicketSummaryBuilder.Build(result, includeFixes: false));
    }
}
