using EventTriage.Core.Analysis;
using EventTriage.Core.Cli;
using EventTriage.Core.Health;
using EventTriage.Core.Models;
using EventTriage.Core.Queries;
using EventTriage.Core.Rules;
using EventTriage.Core.Updates;

namespace EventTriage.Tests;

/// <summary>Since last boot, custom ranges, saved logs, the activity strip, PC comparison and the update check.</summary>
public class Round7Tests
{
    private static readonly DateTime Now = TestData.Now; // 3 Dec 2026 12:00
    private static readonly MachineInfo Machine = new() { ComputerName = "PC01", OsDescription = "Windows 11 Pro", OsBuild = "22631.4460", Uptime = TimeSpan.FromHours(50) };
    private static TriageAnalyzer NewAnalyzer() => new(new RuleEngine(RuleSetLoader.LoadDefault()));

    [Fact]
    public void Since_boot_resolves_to_the_boot_time()
    {
        var boot = Now.AddHours(-5);
        var w = TimeWindow.SinceBoot.ResolveBoot(boot, Now);
        Assert.Equal(TimeSpan.FromHours(5), w.Duration);
        Assert.StartsWith("Since last boot (", w.Label);
        Assert.False(w.NeedsResolving);
        Assert.True(TimeWindow.SinceBoot.NeedsResolving);
    }

    [Fact]
    public void Since_boot_falls_back_to_24_hours_when_boot_is_unknown()
    {
        var w = TimeWindow.SinceBoot.ResolveBoot(null, Now);
        Assert.Equal(TimeSpan.FromHours(24), w.Duration);
        Assert.Contains("unknown", w.Label);
    }

    [Fact]
    public void Since_boot_is_at_least_a_minute()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), TimeWindow.SinceBoot.ResolveBoot(Now.AddSeconds(-5), Now).Duration);
    }

    [Fact]
    public void Fixed_windows_are_left_alone_by_resolve()
    {
        Assert.Same(TimeWindow.SevenDays, TimeWindow.SevenDays.ResolveBoot(Now.AddHours(-1), Now));
    }

    [Fact]
    public void Custom_range_covers_whole_days_and_ends_in_the_past()
    {
        var w = TimeWindow.Between(new DateTime(2026, 11, 28), new DateTime(2026, 11, 30), Now);
        Assert.Equal(new DateTime(2026, 11, 28), w.StartAt(Now));
        Assert.Equal(new DateTime(2026, 12, 1).AddTicks(-1), w.EndAt(Now));
        Assert.True(w.Contains(new DateTime(2026, 11, 30, 23, 0, 0), Now));
        Assert.False(w.Contains(new DateTime(2026, 12, 1, 0, 30, 0), Now));
        Assert.False(w.NeedsResolving);
    }

    [Fact]
    public void Custom_range_ending_today_stops_at_now_and_swaps_reversed_dates()
    {
        var w = TimeWindow.Between(Now.Date, Now.Date.AddDays(-2), Now);
        Assert.Equal(Now.Date.AddDays(-2), w.StartAt(Now));
        Assert.Equal(TimeSpan.Zero, w.EndOffset);
    }

    [Fact]
    public void Window_phrases_read_naturally_in_a_sentence()
    {
        Assert.Equal("from the last 24 hours", TimeWindow.OneDay.FromPhrase);
        Assert.StartsWith("since last boot (", TimeWindow.SinceBoot.ResolveBoot(Now.AddHours(-3), Now).FromPhrase);
        Assert.Equal("from 28 Nov to 30 Nov 2026", TimeWindow.Between(new(2026, 11, 28), new(2026, 11, 30), Now).FromPhrase);
        Assert.Equal("on 2 Dec 2026", TimeWindow.Between(new(2026, 12, 2), new(2026, 12, 2), Now).FromPhrase);
        Assert.Equal("last 7 days", TimeWindow.SevenDays.InlineLabel);
    }

    [Fact]
    public void Query_with_an_end_offset_bounds_both_sides()
    {
        var x = EventQueryBuilder.BuildXPath("Level=2", TimeSpan.FromHours(48), TimeSpan.FromHours(24));
        Assert.Contains("timediff(@SystemTime) <= 172800000", x);
        Assert.Contains("timediff(@SystemTime) >= 86400000", x);
        // The old form is unchanged.
        Assert.Equal("*[System[(Level=2) and TimeCreated[timediff(@SystemTime) <= 3600000]]]", EventQueryBuilder.BuildXPath("Level=2", TimeSpan.FromHours(1)));
    }

    [Fact]
    public void Query_for_a_saved_file_has_no_time_limit()
    {
        var xml = EventQueryBuilder.BuildStructuredQuery(@"file://C:\logs\System.evtx", null, TimeSpan.Zero, [1, 2], [41]);
        Assert.Contains(@"Path=""file://C:\logs\System.evtx""", xml);
        Assert.DoesNotContain("timediff", xml);
        Assert.Contains("Level=1 or Level=2", xml);
    }

    [Fact]
    public void File_window_spans_oldest_to_newest_event()
    {
        var w = TimeWindow.ForFiles(["System.evtx"], Now.AddDays(-3), Now.AddDays(-1), Now);
        Assert.True(w.IsFromFile);
        Assert.Equal(Now.AddDays(-3), w.StartAt(Now));
        Assert.Equal(Now.AddDays(-1), w.EndAt(Now));
        Assert.Contains("System.evtx", w.Label);
    }

    [Fact]
    public void Cli_reads_boot_dates_and_files()
    {
        var o = CliOptions.Parse(["-w", "boot"], out _)!;
        Assert.True(o.Window.IsSinceBoot);

        o = CliOptions.Parse(["--from", "2026-11-28", "--to", "2026-11-30"], out var error)!;
        Assert.Null(error);
        var w = o.ResolveWindow(Now);
        Assert.Equal(new DateTime(2026, 11, 28), w.StartAt(Now));

        o = CliOptions.Parse(["--file", "a.evtx", "--file", "b.evtx"], out _)!;
        Assert.Equal(["a.evtx", "b.evtx"], o.Files);

        Assert.Null(CliOptions.Parse(["--file", "a.evtx", "-c", "PC02"], out error));
        Assert.Contains("--file", error);
        Assert.Null(CliOptions.Parse(["--from", "yesterday-ish"], out error));
    }

    [Fact]
    public void Antivirus_says_exactly_what_is_off()
    {
        var rtOff = HealthEvaluator.Antivirus(new(true, false, 0, "Normal"), []);
        Assert.Equal(StatusColor.Red, rtOff.Status);
        Assert.Equal("Real-time protection is off", rtOff.Value);
        Assert.Contains("Defender is installed", rtOff.Detail);

        var off = HealthEvaluator.Antivirus(new(false, false, null, null), []);
        Assert.Equal("No antivirus running", off.Value);
        Assert.Contains("turned off", off.Detail);
    }

    [Fact]
    public void Activity_strip_buckets_events_and_marks()
    {
        var events = new[]
        {
            TestData.Event("Microsoft-Windows-Kernel-Power", 41, level: EventLevelKind.Critical, time: Now.AddHours(-2).AddMinutes(-30)),
            TestData.Event("Some app", 1, time: Now.AddHours(-2).AddMinutes(-20)),
            TestData.Event("Some app", 1, time: Now.AddMinutes(-10)),
            TestData.Event("Microsoft-Windows-Kernel-General", 12, level: EventLevelKind.Information, time: Now.AddHours(-2).AddMinutes(-25)),
        };
        var result = NewAnalyzer().Analyze(events, Machine, TimeWindow.OneDay, Now, isElevated: true);
        var bars = ActivityStrip.Build(result);
        Assert.Equal(24, bars.Count);
        Assert.Equal(3, bars.Sum(b => b.Events));
        var crashBar = bars[21]; // 09:00-10:00
        Assert.Equal(2, crashBar.Events);
        Assert.Equal(StatusColor.Red, crashBar.Worst);
        Assert.Contains(crashBar.Marks, m => m.Kind == ActivityMarkKind.Boot);
        Assert.Contains(crashBar.Marks, m => m.Kind == ActivityMarkKind.Crash);
        Assert.Equal(1, bars[23].Events);
        Assert.Null(bars[23].Worst); // unflagged error: neutral bar
    }

    [Theory]
    [InlineData(1, 12)]
    [InlineData(24, 24)]
    [InlineData(24 * 7, 7)]
    [InlineData(24 * 30, 30)]
    public void Activity_strip_picks_a_readable_bar_count(int hours, int expected)
    {
        Assert.Equal(expected, ActivityStrip.BucketCountFor(new TimeWindow("x", TimeSpan.FromHours(hours))));
    }

    [Fact]
    public void Comparing_two_pcs_lines_up_problems_health_and_areas()
    {
        var a = NewAnalyzer().Analyze(
            [TestData.Event("disk", 7, time: Now.AddHours(-1))],
            Machine, TimeWindow.OneDay, Now, true, null,
            [new HealthCheck("Pending reboot", StatusColor.Amber, "Yes: Windows Update"), new HealthCheck("Uptime", StatusColor.Green, "2 days")]);
        var b = NewAnalyzer().Analyze([], Machine with { ComputerName = "PC02" }, TimeWindow.OneDay, Now, true, null,
            [new HealthCheck("Pending reboot", StatusColor.Green, "No"), new HealthCheck("Uptime", StatusColor.Green, "2 days")]);

        var c = new PcComparison(a, b);
        Assert.Equal("PC01", c.LeftName);
        Assert.Equal("PC02", c.RightName);

        var reboot = c.Rows.Single(r => r.Section == PcComparison.Health && r.Item == "Pending reboot");
        Assert.True(reboot.Differs);
        Assert.False(c.Rows.Single(r => r.Item == "Uptime" && r.Section == PcComparison.Health).Differs);

        var disk = c.Rows.Single(r => r.Section == PcComparison.Areas);
        Assert.Equal("Disk / storage", disk.Item);
        Assert.Equal("0", disk.Right);
        Assert.True(c.DifferenceCount >= 2);
        Assert.Contains("PC01 vs PC02", c.ToText());
        Assert.Contains("Pending reboot", c.ToText());
        // Health checks that match aren't listed (Uptime appears once, in the Overall section).
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(c.ToText(), "  Uptime:"));
    }

    [Fact]
    public void Comparing_with_a_saved_log_doesnt_list_every_health_check()
    {
        var live = NewAnalyzer().Analyze([], Machine, TimeWindow.OneDay, Now, true, null,
            [new HealthCheck("Free space C:", StatusColor.Green, "50% free"), new HealthCheck("Uptime", StatusColor.Amber, "40 days")]);
        var file = NewAnalyzer().Analyze([], Machine with { ComputerName = "PC09", IsFromFile = true }, TimeWindow.OneDay, Now, true);
        var c = new PcComparison(live, file);
        Assert.DoesNotContain(c.Rows, r => r.Section == PcComparison.Health);
        var row = c.Rows.Single(r => r.Item == "Health checks");
        Assert.Equal("1 of 2 need attention", row.Left);
        Assert.Equal("Not checked (saved log)", row.Right);
    }

    [Fact]
    public void Update_check_reads_github_and_compares_versions()
    {
        var info = UpdateCheck.ParseLatest("""{"tag_name":"v1.7.0","html_url":"https://github.com/x/y/releases/tag/v1.7.0","draft":false,"prerelease":false}""");
        Assert.NotNull(info);
        Assert.Equal(new Version(1, 7, 0), info.Version);
        Assert.True(UpdateCheck.IsNewer(info.Version, new Version(1, 6, 0, 0)));
        Assert.False(UpdateCheck.IsNewer(info.Version, new Version(1, 7, 0)));
        Assert.Contains("1.7.0 is available", UpdateCheck.Describe(info, new Version(1, 6, 0)));
        Assert.Contains("latest version", UpdateCheck.Describe(info, new Version(1, 7, 0)));
        Assert.Null(UpdateCheck.ParseLatest("""{"tag_name":"v2.0.0","prerelease":true}"""));
        Assert.Null(UpdateCheck.ParseLatest("not json"));
        Assert.Equal(new Version(1, 6, 0), UpdateCheck.ParseVersion("1.6.0+abc123"));
    }
}
