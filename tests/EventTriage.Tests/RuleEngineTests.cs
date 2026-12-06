using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Tests;

public class RuleEngineTests
{
    private static readonly RuleEngine Engine = new(RuleSetLoader.LoadDefault());

    /// <summary>Every rule from the spec, using the provider names Windows actually logs.</summary>
    [Theory]
    [InlineData("disk", 7, "System", null, "Disk / storage")]
    [InlineData("disk", 11, "System", null, "Disk / storage")]
    [InlineData("disk", 51, "System", null, "Disk / storage")]
    [InlineData("disk", 153, "System", null, "Disk / storage")]
    [InlineData("storahci", 129, "System", null, "Disk / storage")]
    [InlineData("stornvme", 129, "System", null, "Disk / storage")]
    [InlineData("Ntfs", 55, "System", null, "Disk / storage")]
    [InlineData("Microsoft-Windows-Ntfs", 98, "System", null, "Disk / storage")]
    [InlineData("volmgr", 161, "System", null, "Disk / storage")]
    [InlineData("Microsoft-Windows-Kernel-Power", 41, "System", null, "BSOD / unexpected shutdown")]
    [InlineData("Microsoft-Windows-WER-SystemErrorReporting", 1001, "System", "BugCheck", "BSOD / unexpected shutdown")]
    [InlineData("EventLog", 6008, "System", null, "BSOD / unexpected shutdown")]
    [InlineData("Microsoft-Windows-WHEA-Logger", 17, "System", null, "Hardware errors")]
    [InlineData("Microsoft-Windows-WHEA-Logger", 18, "System", null, "Hardware errors")]
    [InlineData("Microsoft-Windows-WHEA-Logger", 19, "System", null, "Hardware errors")]
    [InlineData("Microsoft-Windows-WHEA-Logger", 47, "System", null, "Hardware errors")]
    [InlineData("Microsoft-Windows-Security-Auditing", 4625, "Security", null, "Failed logons / lockouts")]
    [InlineData("Microsoft-Windows-Security-Auditing", 4740, "Security", null, "Failed logons / lockouts")]
    [InlineData("Service Control Manager", 7000, "System", null, "Service failures")]
    [InlineData("Service Control Manager", 7001, "System", null, "Service failures")]
    [InlineData("Service Control Manager", 7023, "System", null, "Service failures")]
    [InlineData("Service Control Manager", 7031, "System", null, "Service failures")]
    [InlineData("Service Control Manager", 7034, "System", null, "Service failures")]
    [InlineData("Application Error", 1000, "Application", null, "App crashes / hangs")]
    [InlineData("Application Hang", 1002, "Application", null, "App crashes / hangs")]
    [InlineData("Microsoft-Windows-DNS-Client", 1014, "System", null, "Network / DNS")]
    [InlineData("Microsoft-Windows-GroupPolicy", 1129, "System", null, "Group Policy")]
    [InlineData("Microsoft-Windows-GroupPolicy", 1085, "System", null, "Group Policy")]
    public void Spec_rules_match(string provider, int id, string log, string? legacy, string category)
    {
        var match = Engine.Match(TestData.Event(provider, id, log, legacySource: legacy));
        Assert.NotNull(match);
        Assert.Equal(category, match!.Category);
        Assert.False(string.IsNullOrWhiteSpace(match.Explanation));
    }

    [Theory]
    [InlineData("disk", 8)] // right source, wrong ID
    [InlineData("Microsoft-Windows-Kernel-General", 41)] // right ID, wrong source
    [InlineData("Windows Error Reporting", 1001)] // Application-log WER 1001 is not a bugcheck
    public void Non_matching_events_are_not_flagged(string provider, int id)
    {
        Assert.Null(Engine.Match(TestData.Event(provider, id, log: provider == "Windows Error Reporting" ? "Application" : "System")));
    }

    [Fact]
    public void Log_restriction_is_enforced()
    {
        // 4625 only counts when it comes from the Security log.
        Assert.Null(Engine.Match(TestData.Event("Microsoft-Windows-Security-Auditing", 4625, log: "System")));
    }

    [Theory]
    [InlineData("Kernel-Power", "Microsoft-Windows-Kernel-Power")]
    [InlineData("kernel power", "MICROSOFT-WINDOWS-KERNEL-POWER")]
    [InlineData("DNS Client", "Microsoft-Windows-DNS-Client")]
    [InlineData("Service Control Manager", "service control manager")]
    public void Source_names_are_normalised(string a, string b) =>
        Assert.Equal(SourceName.Normalize(a), SourceName.Normalize(b));

    [Fact]
    public void Rule_with_no_log_matches_any_log()
    {
        var set = RuleSetLoader.Parse("""{ "rules": [ { "source": "MyApp", "eventIds": [42], "category": "Custom" } ] }""");
        var engine = new RuleEngine(set);
        Assert.NotNull(engine.Match(TestData.Event("MyApp", 42, log: "Application")));
        Assert.NotNull(engine.Match(TestData.Event("MyApp", 42, log: "System")));
    }

    [Fact]
    public void First_matching_rule_wins()
    {
        var set = RuleSetLoader.Parse("""
            { "rules": [
              { "source": "disk", "eventIds": [7], "category": "First" },
              { "source": "disk", "eventIds": [7], "category": "Second" }
            ] }
            """);
        Assert.Equal("First", new RuleEngine(set).Match(TestData.Event("disk", 7))!.Category);
    }

    [Fact]
    public void Failed_logon_details_include_account_logon_type_and_ip()
    {
        var match = Engine.Match(TestData.FailedLogon());
        Assert.NotNull(match);
        Assert.Equal(@"Account CONTOSO\jsmith, logon type 3 (Network), source IP 203.0.113.7, workstation WS-17", match!.Details);
    }

    [Fact]
    public void Lockout_details_include_account_and_caller()
    {
        var xml = TestData.Xml("Microsoft-Windows-Security-Auditing", 4740,
            [("TargetUserName", "jsmith"), ("TargetDomainName", "LAPTOP-22"), ("TargetSid", "S-1-5-21-1")]);
        var match = Engine.Match(TestData.Event("Microsoft-Windows-Security-Auditing", 4740, "Security", EventLevelKind.Information, xml: xml));
        Assert.Equal("Account jsmith, caller computer LAPTOP-22", match!.Details);
    }

    [Fact]
    public void Positional_details_for_application_crash()
    {
        var xml = TestData.Xml("Application Error", 1000,
            [(null, "OUTLOOK.EXE"), (null, "16.0.1"), (null, "0"), (null, "mso20win32client.dll"), (null, "16.0.1"), (null, "0"), (null, "c0000005")]);
        var match = Engine.Match(TestData.Event("Application Error", 1000, "Application", xml: xml));
        Assert.Equal("OUTLOOK.EXE crashed in mso20win32client.dll, exception c0000005", match!.Details);
    }

    [Fact]
    public void Missing_or_malformed_xml_still_matches_without_details()
    {
        var match = Engine.Match(TestData.Event("Microsoft-Windows-Security-Auditing", 4625, "Security", xml: "<Event><broken"));
        Assert.NotNull(match);
        Assert.Null(match!.Details);
    }

    [Fact]
    public void Security_event_ids_come_from_rules()
    {
        Assert.Equal([4625, 4740], Engine.EventIdsForLog("Security"));
        Assert.Contains(19, Engine.EventIdsForLog("System"));
        Assert.Contains(1000, Engine.EventIdsForLog("Application"));
    }

    [Fact]
    public void Apply_flags_events_in_place()
    {
        var events = new[] { TestData.Event("disk", 7), TestData.Event("SomethingElse", 1) };
        Assert.Equal(1, Engine.Apply(events));
        Assert.NotNull(events[0].Flag);
        Assert.Null(events[1].Flag);
    }
}

public class RuleLevelAndFormatTests
{
    private static readonly RuleEngine Engine = new(RuleSetLoader.LoadDefault());

    [Fact]
    public void Ntfs_98_healthy_info_event_is_not_flagged()
    {
        // Seen on a real Windows Server 2025 box: Ntfs 98 at Information level means "volume is healthy".
        Assert.Null(Engine.Match(TestData.Event("Microsoft-Windows-Ntfs", 98, level: EventLevelKind.Information)));
        Assert.NotNull(Engine.Match(TestData.Event("Microsoft-Windows-Ntfs", 98, level: EventLevelKind.Error)));
        Assert.NotNull(Engine.Match(TestData.Event("Microsoft-Windows-Ntfs", 98, level: EventLevelKind.Warning)));
    }

    [Fact]
    public void Levels_field_parses_from_json()
    {
        var set = RuleSetLoader.Parse("""{ "rules": [ { "source": "x", "eventIds": [1], "category": "C", "levels": ["Error", "AuditFailure"] } ] }""");
        Assert.Equal([EventLevelKind.Error, EventLevelKind.AuditFailure], set.Rules[0].Levels);
    }

    [Fact]
    public void Service_error_code_insertion_strings_are_readable()
    {
        var xml = TestData.Xml("Service Control Manager", 7000, [("param1", "Contoso Agent"), ("param2", "%%1053")]);
        var match = Engine.Match(TestData.Event("Service Control Manager", 7000, xml: xml));
        Assert.StartsWith("Service Contoso Agent: error 1053", match!.Details);
    }

    [Theory]
    [InlineData("%%2", "error 2")]
    [InlineData("1053", "error 1053")]
    [InlineData("not a code", "not a code")]
    public void Win32_formatter(string raw, string expectedPrefix) =>
        Assert.StartsWith(expectedPrefix, DetailTemplate.Win32Error(raw));
}

/// <summary>Cases taken from a real ticket summary on Windows 11 26H2.</summary>
public class RealOutputRegressionTests
{
    private static readonly RuleEngine Engine = new(RuleSetLoader.LoadDefault());

    [Theory]
    [InlineData("%%2147943515", "error 1115")]   // HRESULT 0x8007045B wrapping Win32 1115
    [InlineData("0x8007045B", "error 1115")]
    [InlineData("-2147023781", "error 1115")]    // same HRESULT printed as a signed int
    [InlineData("%%2147942402", "error 2")]      // 0x80070002
    [InlineData("%%2147500037", "error 0x80004005")] // E_FAIL: not a wrapped Win32 code
    [InlineData("%%50", "error 50")]
    public void Hresult_service_codes_are_unwrapped(string raw, string expectedPrefix)
    {
        var text = DetailTemplate.Win32Error(raw)!;
        Assert.StartsWith(expectedPrefix, text);
        Assert.DoesNotContain("%%", text);
    }

    [Fact]
    public void Hresult_in_service_7023_details()
    {
        var xml = TestData.Xml("Service Control Manager", 7023, [("param1", "Contoso Agent"), ("param2", "%%2147942402")]);
        var match = Engine.Match(TestData.Event("Service Control Manager", 7023, xml: xml));
        Assert.StartsWith("Service Contoso Agent: error 2", match!.Details);
    }

    [Theory]
    [InlineData("%%1115")]
    [InlineData("1115")]
    [InlineData("%%2147943515")]
    [InlineData("-2147023781")]
    [InlineData("0x8007045B")]
    [InlineData("0x45b")]
    public void Shutdown_in_progress_7023_is_hidden_in_every_spelling(string code)
    {
        var xml = TestData.Xml("Service Control Manager", 7023, [("param1", "Microsoft Usage and Quality Insights"), ("param2", code)]);
        var e = TestData.Event("Service Control Manager", 7023, xml: xml);
        Assert.Null(Engine.Match(e));
        Assert.NotNull(Engine.MatchIgnore(e));
    }

    [Fact]
    public void Unexpected_shutdown_dates_have_no_invisible_marks()
    {
        // EventLog 6008 as Windows 11 writes it: time and date padded with U+200E left-to-right marks.
        var xml = TestData.Xml("EventLog", 6008, [(null, "6:20:25 PM"), (null, "\u200E12/\u200E3/\u200E2026"), (null, ""), (null, "")]);
        var match = Engine.Match(TestData.Event("EventLog", 6008, xml: xml));
        Assert.Equal("Previous shutdown at 6:20:25 PM on 12/3/2026", match!.Details);
        Assert.DoesNotContain('\u200E', match.Details!);
    }

    [Theory]
    [InlineData("a\u200Eb\u200Fc\u202Ad\u202Ee\u2066f\u2069", "abcdef")]
    [InlineData("plain", "plain")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Strip_bidi_marks(string? input, string expected) =>
        Assert.Equal(expected, TextCleanup.StripBidiMarks(input));

    [Theory]
    [InlineData("0", "No blue screen (bugcheck 0)")]
    [InlineData("159", "Stop code 0x0000009F")]
    public void Kernel_power_bugcheck_code_is_explained(string code, string expected)
    {
        var xml = TestData.Xml("Microsoft-Windows-Kernel-Power", 41, [("BugcheckCode", code), ("PowerButtonTimestamp", "0")]);
        var match = Engine.Match(TestData.Event("Microsoft-Windows-Kernel-Power", 41, level: EventLevelKind.Critical, xml: xml));
        Assert.Equal(expected, match!.Details);
    }
}
