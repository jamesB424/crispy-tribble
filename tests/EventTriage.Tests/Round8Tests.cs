using EventTriage.Core.Analysis;
using EventTriage.Core.Cli;
using EventTriage.Core.Export;
using EventTriage.Core.Health;
using EventTriage.Core.History;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Tests;

/// <summary>More health checks, scan history, rules.json edits, ticket formats, branding and web search.</summary>
public class Round8Tests
{
    private static readonly DateTime Now = TestData.Now;
    private static readonly MachineInfo Machine = new() { ComputerName = "PC01", OsDescription = "Windows 11 Pro", OsBuild = "22631.4460", Uptime = TimeSpan.FromHours(50) };
    private static TriageAnalyzer NewAnalyzer() => new(new RuleEngine(RuleSetLoader.LoadDefault()));

    // ---- Health checks ----

    [Fact]
    public void BitLocker_is_amber_when_the_windows_drive_is_not_protected()
    {
        var c = MoreHealthChecks.BitLocker([new("C:", 0, 0), new("D:", 1, 1)]);
        Assert.Equal(StatusColor.Amber, c.Status);
        Assert.Contains("C: not encrypted", c.Value);
        Assert.Contains("D: protected", c.Detail);
        Assert.Equal(StatusColor.Green, MoreHealthChecks.BitLocker([new("C:", 1, 1)]).Status);
        Assert.Contains("suspended", MoreHealthChecks.BitLocker([new("C:", 0, 1)]).Value);
        Assert.Null(MoreHealthChecks.BitLocker([]).Status);
    }

    [Theory]
    [InlineData(50000u, 45000u, StatusColor.Green)]
    [InlineData(50000u, 35000u, StatusColor.Amber)]
    [InlineData(50000u, 25000u, StatusColor.Red)]
    public void Battery_wear_thresholds(uint designed, uint full, StatusColor expected)
    {
        var c = MoreHealthChecks.Battery([new("Battery", designed, full)])!;
        Assert.Equal(expected, c.Status);
        Assert.EndsWith("of original capacity", c.Value);
    }

    [Fact]
    public void No_battery_means_no_tile()
    {
        Assert.Null(MoreHealthChecks.Battery([]));
        Assert.Null(MoreHealthChecks.Battery([new("Battery", 0, 0)])!.Status);
    }

    [Fact]
    public void Activation_states()
    {
        Assert.Equal(StatusColor.Green, MoreHealthChecks.Activation(1).Status);
        Assert.Equal(StatusColor.Red, MoreHealthChecks.Activation(0).Status);
        Assert.Equal(StatusColor.Amber, MoreHealthChecks.Activation(3).Status);
        Assert.Null(MoreHealthChecks.Activation(null).Status);
    }

    [Fact]
    public void Firewall_off_is_flagged_unless_another_firewall_runs()
    {
        Assert.Equal(StatusColor.Green, MoreHealthChecks.Firewall([("Domain", true), ("Private", true), ("Public", true)], null).Status);
        var partly = MoreHealthChecks.Firewall([("Domain", true), ("Private", false), ("Public", true)], null);
        Assert.Equal(StatusColor.Amber, partly.Status);
        Assert.Equal("Off for Private", partly.Value);
        Assert.Equal(StatusColor.Red, MoreHealthChecks.Firewall([("Domain", false), ("Private", false), ("Public", false)], null).Status);
        Assert.Equal(StatusColor.Green, MoreHealthChecks.Firewall([("Public", false)], "ESET Firewall").Status);
    }

    [Fact]
    public void Device_problems_ignore_disabled_devices()
    {
        Assert.Equal(StatusColor.Green, MoreHealthChecks.DeviceProblems([new("Old webcam", 22)]).Status);
        var c = MoreHealthChecks.DeviceProblems([new("Fingerprint reader", 28), new("Old webcam", 22)]);
        Assert.Equal(StatusColor.Amber, c.Status);
        Assert.Equal("1 device with a problem", c.Value);
        Assert.Contains("no driver installed", c.Detail);
    }

    [Fact]
    public void Tpm_and_secure_boot()
    {
        Assert.Equal(StatusColor.Green, MoreHealthChecks.TpmSecureBoot(true, true, true).Status);
        Assert.Equal(StatusColor.Amber, MoreHealthChecks.TpmSecureBoot(true, true, false).Status);
        Assert.Equal(StatusColor.Amber, MoreHealthChecks.TpmSecureBoot(false, null, true).Status);
        // Not knowing the TPM (no admin rights) doesn't count against it.
        Assert.Equal(StatusColor.Green, MoreHealthChecks.TpmSecureBoot(null, null, true).Status);
        Assert.Null(MoreHealthChecks.TpmSecureBoot(null, null, null).Status);
    }

    // ---- History ----

    private static HistoryEntry H(int hoursAgo, StatusColor s, int problems, int errors = 10) =>
        new(Now.AddHours(-hoursAgo), "Last 24 hours", s, problems, errors, 0);

    [Fact]
    public void Trend_compares_the_latest_scan_with_the_ones_before()
    {
        Assert.Equal(Trend.None, ScanHistory.TrendOf([H(1, StatusColor.Green, 0)]));
        Assert.Equal(Trend.Worse, ScanHistory.TrendOf([H(30, StatusColor.Green, 0), H(20, StatusColor.Green, 0), H(1, StatusColor.Red, 3)]));
        Assert.Equal(Trend.Better, ScanHistory.TrendOf([H(30, StatusColor.Red, 3), H(20, StatusColor.Red, 2), H(1, StatusColor.Green, 0)]));
        Assert.Equal(Trend.Same, ScanHistory.TrendOf([H(30, StatusColor.Amber, 2), H(1, StatusColor.Amber, 2, 12)]));
        Assert.StartsWith("Worse than the last 2 scans", ScanHistory.Describe([H(30, StatusColor.Green, 0), H(20, StatusColor.Green, 0), H(1, StatusColor.Red, 3)]));
    }

    [Fact]
    public void History_file_round_trips_and_is_capped()
    {
        var dir = Path.Combine(Path.GetTempPath(), "et-history-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = ScanHistory.PathFor(dir, "pc01.contoso.local");
            Assert.EndsWith(Path.Combine("history", "PC01.CONTOSO.LOCAL.jsonl"), path);
            for (var i = 0; i < ScanHistory.MaxEntries + 5; i++)
                ScanHistory.Append(path, H(100 - i, StatusColor.Amber, i));
            File.AppendAllText(path, "not json\n");
            var loaded = ScanHistory.Load(path);
            Assert.Equal(ScanHistory.MaxEntries, loaded.Count);
            Assert.Equal(ScanHistory.MaxEntries + 4, loaded[^1].Problems);
            Assert.Equal(StatusColor.Amber, loaded[0].Status);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void History_entry_counts_problems_and_errors()
    {
        var r = NewAnalyzer().Analyze([TestData.Event("disk", 7), TestData.Event("Some-App", 1)], Machine, TimeWindow.OneDay, Now, true, null,
            [new HealthCheck("Pending reboot", StatusColor.Amber, "Yes")]);
        var e = HistoryEntry.From(r);
        Assert.Equal(2, e.Errors);
        Assert.Equal(1, e.HealthWarnings);
        Assert.True(e.Problems >= 1);
        Assert.Equal(r.OverallStatus, e.Status);
    }

    // ---- rules.json edits ----

    [Fact]
    public void Adding_an_ignore_entry_keeps_comments_and_hides_the_event()
    {
        var json = RuleSetLoader.LoadDefaultJson();
        var e = TestData.Event("Vendor-Agent", 4242, log: "Application");
        var edited = RuleFileEditor.AddIgnore(json, RuleFileEditor.IgnoreFor(e, "Noise from the vendor agent"));
        Assert.Equal(json.Split("//").Length, edited.Split("//").Length); // comments survive
        var set = RuleSetLoader.Parse(edited);
        Assert.Equal(RuleSetLoader.Parse(json).Ignore.Count + 1, set.Ignore.Count);
        Assert.NotNull(new RuleEngine(set).MatchIgnore(e));
    }

    [Fact]
    public void Adding_a_rule_flags_the_event()
    {
        var e = TestData.Event("Vendor-Agent", 4243, log: "Application");
        var rule = RuleFileEditor.RuleFor(e, "Security software", RuleSeverity.High, "Agent lost contact", "The agent can't reach its server.", null);
        var set = RuleSetLoader.Parse(RuleFileEditor.AddRule(RuleSetLoader.LoadDefaultJson(), rule));
        var match = new RuleEngine(set).Match(e);
        Assert.NotNull(match);
        Assert.Equal("Agent lost contact", match!.Title);
        Assert.Equal(RuleSeverity.High, match.Severity);
    }

    [Fact]
    public void Editor_handles_empty_and_missing_arrays()
    {
        var e = TestData.Event("X", 1);
        var empty = RuleFileEditor.AddIgnore("{\n  \"rules\": [],\n  \"ignore\": []\n}", RuleFileEditor.IgnoreFor(e, "r"));
        Assert.Single(RuleSetLoader.Parse(empty).Ignore);
        var missing = RuleFileEditor.AddIgnore("{\n  \"rules\": []\n}", RuleFileEditor.IgnoreFor(e, "r"));
        Assert.Single(RuleSetLoader.Parse(missing).Ignore);
        var bare = RuleFileEditor.AddRule("{}", RuleFileEditor.RuleFor(e, "Other", RuleSeverity.Low, null, null, null));
        Assert.Single(RuleSetLoader.Parse(bare).Rules);
    }

    [Fact]
    public void Editor_writes_a_backup()
    {
        var dir = Path.Combine(Path.GetTempPath(), "et-rules-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "rules.json");
            File.WriteAllText(path, RuleSetLoader.LoadDefaultJson());
            RuleFileEditor.AddToFile(path, j => RuleFileEditor.AddIgnore(j, RuleFileEditor.IgnoreFor(TestData.Event("X", 2), "r")));
            Assert.True(File.Exists(path + ".bak"));
            Assert.Contains("\"X\"", File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // ---- Ticket formats, branding, web search ----

    private static TriageResult Sample() => NewAnalyzer().Analyze(
        [TestData.Event("disk", 7, time: Now.AddHours(-2)), TestData.Event("Microsoft-Windows-Kernel-Power", 41, time: Now.AddHours(-1))],
        Machine, TimeWindow.OneDay, Now, true, null, [new HealthCheck("Pending reboot", StatusColor.Amber, "Yes", null, "Restart it.")]);

    [Fact]
    public void Markdown_ticket_has_heading_and_bullets()
    {
        var md = TicketFormats.Build(Sample(), TicketFormat.Markdown);
        Assert.StartsWith("### EventTriage: PC01 - ", md);
        Assert.Contains("**Health**", md);
        Assert.Contains("- **[AMBER] Pending reboot: Yes**", md);
        Assert.Contains("**Flagged issues**", md);
    }

    [Fact]
    public void Short_ticket_is_a_few_lines()
    {
        var text = TicketFormats.Build(Sample(), TicketFormat.Short);
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("PC01: ", lines[0]);
        Assert.InRange(lines.Length, 2, 10);
        Assert.Contains(lines, l => l.Contains("Pending reboot"));
    }

    [Fact]
    public void Plain_format_is_the_existing_summary()
    {
        var r = Sample();
        Assert.Equal(TicketSummaryBuilder.Build(r), TicketFormats.Build(r, TicketFormat.Plain));
    }

    [Fact]
    public void Branding_puts_name_and_logo_on_reports()
    {
        var logo = Path.Combine(Path.GetTempPath(), "et-logo-" + Guid.NewGuid().ToString("N") + ".png");
        File.WriteAllBytes(logo, [0x89, 0x50, 0x4E, 0x47, 1, 2, 3]);
        try
        {
            var b = ReportBranding.From("Contoso IT <Support>", logo);
            Assert.StartsWith("data:image/png;base64,", b.LogoDataUri);
            var html = HtmlReportBuilder.Build(Sample(), branding: b);
            Assert.Contains("class=\"brand\"", html);
            Assert.Contains("Contoso IT &lt;Support&gt;", html);
            Assert.Contains("Prepared by Contoso IT", html);
            Assert.DoesNotContain("class=\"brand\"", HtmlReportBuilder.Build(Sample()));
            Assert.Contains("class=\"brand\"", FleetReport.Html([], TimeWindow.OneDay, Now, branding: b));
        }
        finally
        {
            File.Delete(logo);
        }
    }

    [Fact]
    public void Branding_ignores_unsupported_or_missing_logos()
    {
        Assert.Null(ReportBranding.From("X", "nope.png").LogoDataUri);
        Assert.Null(ReportBranding.From("X", "logo.exe").LogoDataUri);
        Assert.True(ReportBranding.From(" ", null).IsEmpty);
    }

    [Fact]
    public void Web_search_sends_only_source_and_id()
    {
        Assert.Equal("\"Kernel-Power\" event ID 41", WebSearch.QueryFor("Microsoft-Windows-Kernel-Power", 41));
        var url = WebSearch.UrlFor("Application Error", 1000);
        Assert.StartsWith("https://www.google.com/search?q=", url);
        Assert.Contains("%22Application%20Error%22%20event%20ID%201000", url);
    }

    [Fact]
    public void Cli_accepts_new_formats_and_branding()
    {
        var o = CliOptions.Parse(["-f", "md", "--brand-name", "Contoso IT", "--brand-logo", "logo.png"], out var error)!;
        Assert.Null(error);
        Assert.Equal(OutputFormat.Markdown, o.Format);
        Assert.Equal("Contoso IT", o.BrandName);
        Assert.Equal("logo.png", o.BrandLogo);
        Assert.Equal(OutputFormat.Short, CliOptions.Parse(["-f", "short"], out _)!.Format);
        Assert.Null(CliOptions.Parse(["--brand-name"], out error));
        Assert.NotNull(error);
    }
}
