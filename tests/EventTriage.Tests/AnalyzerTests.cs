using EventTriage.Core.Analysis;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Tests;

public class AnalyzerTests
{
    private static readonly MachineInfo Machine = new() { ComputerName = "PC01", OsDescription = "Windows 11 Pro", OsBuild = "22631.4460", Uptime = TimeSpan.FromHours(50) };
    private static TriageAnalyzer NewAnalyzer() => new(new RuleEngine(RuleSetLoader.LoadDefault()));

    private static TriageResult Analyze(params TriageEvent[] events) =>
        NewAnalyzer().Analyze(events, Machine, TimeWindow.OneDay, TestData.Now, isElevated: true);

    [Fact]
    public void Groups_by_source_with_count_last_seen_and_highest_level()
    {
        var result = Analyze(
            TestData.Event("disk", 7, time: TestData.Now.AddHours(-3)),
            TestData.Event("disk", 7, time: TestData.Now.AddHours(-1)),
            TestData.Event("disk", 999, level: EventLevelKind.Critical, time: TestData.Now.AddHours(-2)),
            TestData.Event("Other", 1));

        var disk = result.Groups.Single(g => g.Source == "disk");
        Assert.Equal(3, disk.Count);
        Assert.Equal(TestData.Now.AddHours(-1), disk.LastSeen);
        Assert.Equal(EventLevelKind.Critical, disk.HighestLevel);
        Assert.Equal(TestData.Now.AddHours(-1), disk.Events[0].TimeCreated); // newest first
        Assert.Equal("disk", result.Groups[0].Source); // flagged groups sort first
    }

    [Fact]
    public void Groups_use_legacy_source_name_when_present()
    {
        var result = Analyze(TestData.Event("Microsoft-Windows-WER-SystemErrorReporting", 1001, legacySource: "BugCheck"));
        Assert.Equal("BugCheck", Assert.Single(result.Groups).Source);
    }

    [Fact]
    public void Unflagged_warnings_are_dropped_but_flagged_warnings_kept()
    {
        var result = Analyze(
            TestData.Event("Microsoft-Windows-WHEA-Logger", 19, level: EventLevelKind.Warning),
            TestData.Event("SomeProvider", 19, level: EventLevelKind.Warning));
        var e = Assert.Single(result.Events);
        Assert.Equal("Microsoft-Windows-WHEA-Logger", e.ProviderName);
    }

    [Fact]
    public void Dashboard_lists_every_category_with_green_when_clean()
    {
        var result = Analyze(TestData.Event("Other", 1));
        Assert.Equal(13, result.Categories.Count);
        Assert.All(result.Categories, c => Assert.Equal(StatusColor.Green, c.Status));
        Assert.Equal(StatusColor.Green, result.OverallStatus);
        Assert.Equal("No known issues found.", result.TopIssuesLine);
    }

    [Fact]
    public void High_severity_is_red_and_medium_is_amber()
    {
        var result = Analyze(
            TestData.Event("disk", 7),
            TestData.Event("Service Control Manager", 7000));
        Assert.Equal(StatusColor.Red, result.Categories.Single(c => c.Category == "Disk / storage").Status);
        Assert.Equal(StatusColor.Amber, result.Categories.Single(c => c.Category == "Service failures").Status);
        Assert.Equal(StatusColor.Red, result.OverallStatus);
    }

    [Fact]
    public void Escalation_threshold_turns_category_red()
    {
        var few = Analyze(Enumerable.Range(0, 9).Select(_ => TestData.FailedLogon()).ToArray());
        Assert.Equal(StatusColor.Amber, few.Categories.Single(c => c.Category == "Failed logons / lockouts").Status);

        var many = Analyze(Enumerable.Range(0, 10).Select(_ => TestData.FailedLogon()).ToArray());
        var cat = many.Categories.Single(c => c.Category == "Failed logons / lockouts");
        Assert.Equal(StatusColor.Red, cat.Status);
        Assert.True(cat.Issues.Single().Escalated);
    }

    [Fact]
    public void Issue_details_are_counted()
    {
        var result = Analyze(
            TestData.FailedLogon("alice"), TestData.FailedLogon("alice"), TestData.FailedLogon("bob"));
        var issue = result.Categories.Single(c => c.Category == "Failed logons / lockouts").Issues.Single();
        Assert.Equal(3, issue.Count);
        Assert.Equal(2, issue.TopDetails[0].Count);
        Assert.Contains("alice", issue.TopDetails[0].Detail);
    }

    [Fact]
    public void Top_issues_line_orders_by_severity_then_count()
    {
        var result = Analyze(
            TestData.Event("Application Error", 1000, "Application"),
            TestData.Event("Application Error", 1000, "Application"),
            TestData.Event("Application Error", 1000, "Application"),
            TestData.Event("Microsoft-Windows-WER-SystemErrorReporting", 1001, legacySource: "BugCheck"),
            TestData.Event("Microsoft-Windows-Kernel-Power", 41, level: EventLevelKind.Critical));
        // The restart finding leads, then issues by severity and count.
        Assert.Equal("Top issues: Unexpected restart at 2026-12-03 12:00 (cause not recorded), Blue screen (BSOD) x1, Unexpected restart x1", result.TopIssuesLine);
    }
}

public class NoiseControlTests
{
    private static readonly MachineInfo Machine = new() { ComputerName = "PC01" };
    private static TriageAnalyzer NewAnalyzer() => new(new RuleEngine(RuleSetLoader.LoadDefault()));

    [Fact]
    public void Dcom_10016_is_hidden_but_counted()
    {
        var result = NewAnalyzer().Analyze(
        [
            TestData.Event("Microsoft-Windows-DistributedCOM", 10016, legacySource: "DCOM"),
            TestData.Event("Microsoft-Windows-DistributedCOM", 10016, legacySource: "DCOM"),
            TestData.Event("Some App", 5),
        ], Machine, TimeWindow.OneDay, TestData.Now);

        Assert.Single(result.Events);
        Assert.Equal(2, result.IgnoredEvents.Count);
        Assert.DoesNotContain(result.Groups, g => g.Source == "DCOM");
        Assert.Contains(result.GroupsIncludingIgnored!, g => g.Source == "DCOM" && g.IsAllIgnored);
        Assert.Equal("DCOM 10016 x2", result.IgnoredSummary());
        Assert.Equal("No known issues found.", result.TopIssuesLine);
    }

    [Fact]
    public void Ignored_events_are_noted_in_ticket_and_kept_in_csv()
    {
        var result = NewAnalyzer().Analyze(
            [TestData.Event("Microsoft-Windows-DistributedCOM", 10016)], Machine, TimeWindow.OneDay, TestData.Now);
        Assert.Contains("Known-harmless events hidden: 1 (Microsoft-Windows-DistributedCOM 10016 x1)", EventTriage.Core.Export.TicketSummaryBuilder.Build(result));
        Assert.Contains("DCOM permission noise", EventTriage.Core.Export.CsvExporter.Build(result));
    }

    [Fact]
    public void Culprit_rule_beats_ignore_entry()
    {
        var set = RuleSetLoader.Parse("""
            { "rules": [ { "source": "x", "eventIds": [1], "category": "C" } ],
              "ignore": [ { "source": "x", "eventIds": [1], "reason": "noise" } ] }
            """);
        var result = new TriageAnalyzer(new RuleEngine(set)).Analyze([TestData.Event("x", 1)], Machine, TimeWindow.OneDay, TestData.Now);
        Assert.Single(result.Events);
        Assert.Empty(result.IgnoredEvents);
    }

    [Fact]
    public void Ignore_entry_can_target_message_text()
    {
        var set = RuleSetLoader.Parse("""
            { "rules": [],
              "ignore": [ { "source": "x", "eventIds": [1], "messageContains": ["known benign"], "reason": "noise" } ] }
            """);
        var engine = new RuleEngine(set);
        Assert.NotNull(engine.MatchIgnore(TestData.Event("x", 1, message: "This is KNOWN BENIGN text")));
        Assert.Null(engine.MatchIgnore(TestData.Event("x", 1, message: "Something else")));
    }

    [Fact]
    public void Ignore_entry_needs_event_ids()
    {
        var ex = Assert.Throws<RuleSetException>(() => RuleSetLoader.Parse("""{ "rules": [], "ignore": [ { "source": "x" } ] }"""));
        Assert.Contains("Ignore entry #1", ex.Message);
    }

    [Theory]
    [InlineData("ESENT", 455, "Application")]
    [InlineData("Microsoft-Windows-Security-SPP", 16385, "Application")]
    [InlineData("Schannel", 36887, "System")]
    public void Default_noise_list(string provider, int id, string log) =>
        Assert.NotNull(new RuleEngine(RuleSetLoader.LoadDefault()).MatchIgnore(TestData.Event(provider, id, log)));
}
