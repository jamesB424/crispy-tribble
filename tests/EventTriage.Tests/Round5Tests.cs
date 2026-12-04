using EventTriage.Core.Analysis;
using EventTriage.Core.Health;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Tests;

/// <summary>Fixes from a real report: a Dell laptop with SentinelOne, Defender for Endpoint and Huntress.</summary>
public class Round5Tests
{
    private static readonly MachineInfo Machine = new() { ComputerName = "APEX-TEST", OsDescription = "Windows 11 Pro", OsBuild = "26100.1" };
    private static readonly RuleEngine Engine = new(RuleSetLoader.LoadDefault());
    private static readonly DateTime Now = TestData.Now;
    private const string PerfLog = "Microsoft-Windows-Diagnostics-Performance/Operational";

    private static TriageResult Analyze(IReadOnlyList<HealthCheck>? health = null, params TriageEvent[] events) =>
        new TriageAnalyzer(Engine).Analyze(events, Machine, TimeWindow.OneDay, Now, isElevated: true, health: health);

    private static TriageEvent Boot(DateTime at, long total, EventLevelKind level = EventLevelKind.Warning) =>
        TestData.Event("Microsoft-Windows-Diagnostics-Performance", 100, log: PerfLog, level: level, time: at,
            xml: TestData.Xml("Microsoft-Windows-Diagnostics-Performance", 100, [("BootTime", total.ToString()), ("MainPathBootTime", (total / 3).ToString()), ("BootPostBootTime", (total / 2).ToString())]));

    private static TriageEvent Culprit(int id, DateTime at, string file, string friendly, long degradation) =>
        TestData.Event("Microsoft-Windows-Diagnostics-Performance", id, log: PerfLog, level: EventLevelKind.Warning, time: at,
            xml: TestData.Xml("Microsoft-Windows-Diagnostics-Performance", id, [("Name", file), ("FriendlyName", friendly), ("DegradationTime", degradation.ToString())]));

    [Fact]
    public void Culprit_details_skip_blank_friendly_names()
    {
        var m = Engine.Match(Culprit(101, Now, "svchost.exe", "", 2_500))!;
        Assert.Equal("svchost.exe +2.5 s", m.Details);
        Assert.Null(m.Rule.EscalateAtCount);
    }

    [Theory]
    [InlineData(EventLevelKind.Warning)]
    [InlineData(EventLevelKind.Critical)]
    public void A_normal_boot_with_minor_culprits_makes_no_finding(EventLevelKind level)
    {
        var at = Now.AddHours(-3);
        var events = new List<TriageEvent> { Boot(at, 92_859, level) };
        for (var i = 0; i < 14; i++) events.Add(Culprit(101, at.AddSeconds(i), "svchost.exe", "", 1_000 + i * 100));
        var result = Analyze(null, [.. events]);
        Assert.DoesNotContain(result.Findings, f => f.Title.Contains("Slow", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(result.Groups, g => g.Events.Any(e => e.EventId == 100));
        // 14 culprits no longer push the category to red
        Assert.NotEqual(StatusColor.Red, result.Categories.Single(c => c.Category == "Slow boot / logon").Status);
    }

    [Fact]
    public void Big_culprit_on_a_normal_boot_points_past_windows_and_security_agents()
    {
        var at = Now.AddHours(-3);
        var result = Analyze(null, Boot(at, 92_859, EventLevelKind.Critical),
            Culprit(101, at, "svchost.exe", "", 40_000),
            Culprit(101, at, "SentinelAgent.exe", "Sentinel Agent", 25_000),
            Culprit(101, at, "OneDrive.exe", "Microsoft OneDrive", 12_000));
        var f = Assert.Single(result.Findings, x => x.Title.StartsWith("Slow to start"));
        Assert.Equal("Slow to start: svchost.exe, SentinelAgent.exe (boot took 92.9 s)", f.Title);
        Assert.Equal(StatusColor.Amber, f.Severity);
        Assert.Contains("Slowest: svchost.exe +40.0 s, Sentinel Agent (SentinelAgent.exe) +25.0 s, Microsoft OneDrive (OneDrive.exe) +12.0 s.", f.Detail);
        Assert.StartsWith("SentinelAgent.exe is SentinelOne's agent.", f.Fix);
        Assert.Contains("don't disable it", f.Fix);
    }

    [Fact]
    public void Only_very_slow_boots_are_red()
    {
        var at = Now.AddHours(-3);
        Assert.Equal(StatusColor.Amber, Analyze(null, Boot(at, 150_000)).Findings.Single(f => f.Title.StartsWith("Slow startup")).Severity);
        Assert.Equal(StatusColor.Red, Analyze(null, Boot(at, 320_000)).Findings.Single(f => f.Title.StartsWith("Slow startup")).Severity);
    }

    private static TriageEvent SmartCardLogon(string user, string subStatus = "0xc0000380") =>
        TestData.Event("Microsoft-Windows-Security-Auditing", 4625, log: "Security", level: EventLevelKind.AuditFailure,
            xml: TestData.Xml("Microsoft-Windows-Security-Auditing", 4625,
                [("SubjectUserName", "APEX-TEST$"), ("TargetUserName", user), ("TargetDomainName", "-"), ("Status", "0xc000006d"), ("SubStatus", subStatus),
                 ("LogonType", "2"), ("ProcessName", "C:\\Windows\\System32\\svchost.exe"), ("IpAddress", "127.0.0.1")]));

    [Fact]
    public void Smart_card_probe_from_system_is_ignored()
    {
        var e = SmartCardLogon("-");
        Assert.Null(Engine.Match(e));
        Assert.NotNull(Engine.MatchIgnore(e));
    }

    [Fact]
    public void Smart_card_failure_for_a_user_is_low()
    {
        var m = Engine.Match(SmartCardLogon("jim", "0xC0000380"))!;
        Assert.Equal("Smart card logon failed", m.Rule.Title);
        Assert.Equal(RuleSeverity.Low, m.Rule.Severity);
        Assert.Equal("Failed logon", Engine.Match(TestData.FailedLogon())!.Rule.Title);
    }

    [Theory]
    [InlineData("Microsoft-Windows-Security-Kerberos", "Kerberos", 11, "The Distinguished Name in the subject field of your smart card logon certificate does not contain enough information to identify the appropriate domain on an non-domain joined computer.")]
    [InlineData("Microsoft-Windows-HAL", null, 20, "The hardware real-time clock was not queried because evaluation of the ACPI Time and Alarm Device method failed.  Status: 0xC00000BB.")]
    [InlineData("Microsoft-Windows-HAL", null, 21, "The hardware real-time clock was not set because evaluation of the ACPI Time and Alarm Device method failed.  Status: 0xC00000BB.")]
    [InlineData("Microsoft-Windows-Kernel-Boot", null, 29, "Windows failed fast startup with error status 0xC00000D4.")]
    [InlineData(".NET Runtime", null, 1022, ".NET Runtime version 4.0.30319.0 - There was a failure initializing profiling API attach infrastructure.")]
    public void Harmless_events_from_the_report_are_ignored(string provider, string? legacy, int id, string message)
    {
        var log = provider == ".NET Runtime" ? "Application" : "System";
        var e = TestData.Event(provider, id, log: log, legacySource: legacy, message: message);
        Assert.Null(Engine.Match(e));
        Assert.NotNull(Engine.MatchIgnore(e));
    }

    [Fact]
    public void Embedded_controller_timeout_is_a_low_hardware_issue()
    {
        var m = Engine.Match(TestData.Event("ACPI", 13, message: ": The embedded controller (EC) did not respond within the specified timeout period."))!;
        Assert.Equal("Embedded controller timeout", m.Rule.Title);
        Assert.Equal("Hardware errors", m.Rule.Category);
        Assert.Equal(RuleSeverity.Low, m.Rule.Severity);
    }

    private static TriageEvent ServiceCrash(string name, DateTime at) =>
        TestData.Event("Service Control Manager", 7034, time: at,
            xml: TestData.Xml("Service Control Manager", 7034, [("param1", name), ("param2", "1")]));

    [Fact]
    public void Security_agent_crashes_next_to_another_av_make_a_finding()
    {
        var health = new List<HealthCheck> { new("Antivirus", StatusColor.Green, "Sentinel Agent on") };
        var result = Analyze(health,
            ServiceCrash("Windows Defender Advanced Threat Protection Service", Now.AddHours(-1)),
            ServiceCrash("Windows Defender Advanced Threat Protection Service", Now.AddHours(-2)),
            ServiceCrash("Windows Defender Advanced Threat Protection Service", Now.AddHours(-3)),
            ServiceCrash("Windows Defender Advanced Threat Protection Service", Now.AddHours(-4)),
            ServiceCrash("Huntress Rio Service", Now.AddHours(-5)),
            ServiceCrash("Print Spooler", Now.AddHours(-6)));
        var f = Assert.Single(result.Findings, x => x.Title.Contains("keeps crashing"));
        Assert.Equal("Microsoft Defender for Endpoint keeps crashing alongside Huntress and SentinelOne", f.Title);
        Assert.Contains("crashed 5 time(s): Windows Defender Advanced Threat Protection Service x4, Huntress Rio Service x1", f.Detail);
        Assert.Contains("passive mode", f.Fix);
        Assert.Equal(StatusColor.Amber, f.Severity);
    }

    [Fact]
    public void One_crash_of_a_lone_agent_is_not_a_finding()
    {
        var result = Analyze(null, ServiceCrash("Huntress Rio Service", Now.AddHours(-1)), ServiceCrash("Print Spooler", Now.AddHours(-2)));
        Assert.DoesNotContain(result.Findings, x => x.Title.Contains("keeps crashing"));
    }

    [Fact]
    public void Html_report_leads_with_a_plain_verdict_and_collapses_the_raw_detail()
    {
        var health = new List<HealthCheck> { new("Antivirus", StatusColor.Green, "Sentinel Agent on"), new("Free space C:", StatusColor.Red, "3 GB free", "Under 5%", "Free up space") };
        var result = Analyze(health,
            ServiceCrash("Windows Defender Advanced Threat Protection Service", Now.AddHours(-1)),
            ServiceCrash("Windows Defender Advanced Threat Protection Service", Now.AddHours(-2)),
            TestData.FailedLogon());
        var html = EventTriage.Core.Export.HtmlReportBuilder.Build(result);

        Assert.Contains("<div class=\"headline\">Needs attention</div>", html);
        Assert.Contains("From the last 24 hours: 1 problem with a suggested fix, 1 health check to look at and 1 other logged issue.", html);
        var wrong = html.IndexOf("<h2>What's wrong and what to do</h2>", StringComparison.Ordinal);
        var other = html.IndexOf("<h2>Other things in the logs</h2>", StringComparison.Ordinal);
        var more = html.IndexOf("<h2>More detail</h2>", StringComparison.Ordinal);
        Assert.True(wrong > 0 && wrong < other && other < more);
        Assert.Contains("&#10003; Fine: Antivirus.", html);
        Assert.DoesNotContain("<details open", html);
        Assert.DoesNotContain("class=\"tile", html);
    }
}
