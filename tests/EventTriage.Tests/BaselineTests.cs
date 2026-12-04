using EventTriage.Core.Analysis;
using EventTriage.Core.Baselines;
using EventTriage.Core.Cli;
using EventTriage.Core.Export;
using EventTriage.Core.Health;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Tests;

public class BaselineTests
{
    private static readonly MachineInfo Machine = new() { ComputerName = "PC01", OsDescription = "Windows 11 Pro", OsBuild = "26100.1", Uptime = TimeSpan.FromHours(5) };
    private static readonly DateTime SavedAt = TestData.Now.AddDays(-2);

    private static TriageResult Analyze(DateTime at, IReadOnlyList<HealthCheck>? health, params TriageEvent[] events) =>
        new TriageAnalyzer(new RuleEngine(RuleSetLoader.LoadDefault()))
            .Analyze(events, Machine, TimeWindow.SevenDays, at, isElevated: true, health: health);

    private static readonly HealthCheck RebootPending = new("Pending reboot", StatusColor.Amber, "Yes");
    private static readonly HealthCheck NoReboot = new("Pending reboot", StatusColor.Green, "No");

    /// <summary>Baseline taken two days ago: bob failing logons, one app error.</summary>
    private static Baseline Before() => Baseline.From(Analyze(SavedAt, [RebootPending],
        TestData.FailedLogon("bob", time: SavedAt.AddHours(-3)),
        TestData.FailedLogon("bob", time: SavedAt.AddHours(-2)),
        TestData.Event("Contoso-Agent", 1000, log: "Application", time: SavedAt.AddHours(-1))));

    [Fact]
    public void Baseline_keys_flagged_events_by_issue_and_details()
    {
        var b = Before();
        Assert.Equal("PC01", b.Computer);
        Assert.Equal(SavedAt, b.SavedAt);
        Assert.Equal(2, b.Entries.Count);
        var logon = Assert.Single(b.Entries.Values, e => e.Flagged);
        Assert.Equal(2, logon.Count);
        Assert.Contains("bob", logon.Label);
        Assert.Equal("Amber", b.Health["Pending reboot"]);
    }

    [Fact]
    public void Round_trips_through_json_and_file()
    {
        var b = Before();
        var back = Baseline.Parse(b.ToJson());
        Assert.Equal(b.SavedAt, back.SavedAt);
        Assert.Equal(b.Entries.Keys.Order(), back.Entries.Keys.Order());

        var path = Path.Combine(Path.GetTempPath(), "et-tests", Guid.NewGuid().ToString("N"), "pc.json");
        b.Save(path);
        Assert.Equal(b.Entries.Count, Baseline.Load(path).Entries.Count);
        Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
    }

    [Fact]
    public void Bad_file_is_a_format_error()
    {
        Assert.Throws<FormatException>(() => Baseline.Parse("{ not json"));
        Assert.Throws<FormatException>(() => Baseline.Parse("null"));
    }

    [Fact]
    public void Default_path_is_per_computer_and_safe()
    {
        var p = Baseline.DefaultPath("settings", " pc01 ");
        Assert.Equal(Path.Combine("settings", "baselines", "PC01.json"), p);
        Assert.DoesNotContain(":", Path.GetFileName(Baseline.DefaultPath("s", "a:b")));
    }

    [Fact]
    public void Comparison_finds_new_recurring_gone_and_health_changes()
    {
        var current = Analyze(TestData.Now, [NoReboot],
            // before the baseline: already known, not "since"
            TestData.FailedLogon("bob", time: SavedAt.AddHours(-3)),
            TestData.Event("Contoso-Agent", 1000, log: "Application", time: SavedAt.AddHours(-1)),
            // since: bob again (fix didn't hold), and a new account
            TestData.FailedLogon("bob", time: TestData.Now.AddHours(-1)),
            TestData.FailedLogon("alice", time: TestData.Now.AddHours(-1)),
            TestData.FailedLogon("alice", time: TestData.Now.AddMinutes(-30)));

        var c = new BaselineComparison(Before(), current);

        Assert.Equal(3, c.SinceBaseline.Count);
        var newKind = Assert.Single(c.NewKinds);
        Assert.Contains("alice", newKind.Label);
        Assert.Equal(2, newKind.Count);
        Assert.True(newKind.Flagged);
        var recurring = Assert.Single(c.Recurring);
        Assert.Contains("bob", recurring.Label);
        Assert.Empty(c.NotSeenSince);
        Assert.Equal(["Pending reboot: Amber → Green"], c.HealthChanges);

        Assert.True(c.IsNewKind(current.Events.First(e => e.Xml.Contains("alice"))));
        Assert.False(c.IsNewKind(current.Events.First(e => e.Xml.Contains("bob") && e.TimeCreated > SavedAt)));
        Assert.False(c.IsNew(current.Events.First(e => e.TimeCreated < SavedAt)));
        Assert.Contains("3 event(s), 1 new kind(s), 1 recurring", c.Headline);
    }

    [Fact]
    public void Quiet_since_baseline_lists_issues_not_seen_again()
    {
        var current = Analyze(TestData.Now, null, TestData.FailedLogon("bob", time: SavedAt.AddHours(-2)));
        var c = new BaselineComparison(Before(), current);
        Assert.Empty(c.SinceBaseline);
        Assert.Empty(c.NewKinds);
        Assert.Single(c.NotSeenSince);
        Assert.Contains("0 event(s)", c.Headline);
    }

    [Fact]
    public void Ticket_and_json_include_the_comparison()
    {
        var current = Analyze(TestData.Now, null, TestData.FailedLogon("alice", time: TestData.Now.AddHours(-1)));
        var c = new BaselineComparison(Before(), current);

        var text = TicketSummaryBuilder.Build(current, comparison: c);
        Assert.Contains("Since baseline", text);
        Assert.Contains("New: ", text);
        Assert.Contains("Not seen since: ", text);
        Assert.DoesNotContain("Since baseline", TicketSummaryBuilder.Build(current));

        var json = System.Text.Json.JsonDocument.Parse(JsonReportBuilder.Build(current, false, c)).RootElement;
        Assert.Equal(1, json.GetProperty("baseline").GetProperty("eventsSince").GetInt32());
    }

    [Fact]
    public void Cli_parses_baseline_options()
    {
        var o = CliOptions.Parse(["--baseline", "b.json", "--save-baseline", "new.json"], out var error)!;
        Assert.Null(error);
        Assert.Equal("b.json", o.BaselinePath);
        Assert.Equal("new.json", o.SaveBaselinePath);
        Assert.Null(CliOptions.Parse(["--baseline"], out error));
        Assert.NotNull(error);
    }
}
