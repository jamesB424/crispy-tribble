using EventTriage.Core.Analysis;
using EventTriage.Core.Export;
using EventTriage.Core.Health;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Tests;

public class HealthTests
{
    private const ulong GB = 1024UL * 1024 * 1024;

    [Theory]
    [InlineData(500, 200, StatusColor.Green)]
    [InlineData(500, 60, StatusColor.Amber)]    // 12%
    [InlineData(500, 20, StatusColor.Red)]      // 4%
    [InlineData(100, 12, StatusColor.Amber)]    // 12 GB
    [InlineData(2000, 4, StatusColor.Red)]      // under 5 GB even though... 0.2%
    [InlineData(4000, 300, StatusColor.Amber)]  // 7.5% of a big drive
    public void Free_space_thresholds(ulong sizeGb, ulong freeGb, StatusColor expected)
    {
        var check = HealthEvaluator.FreeSpace(new VolumeInfo("C:", sizeGb * GB, freeGb * GB));
        Assert.Equal(expected, check.Status);
        Assert.Equal("Free space C:", check.Name);
        Assert.Equal(expected != StatusColor.Green, check.Fix is not null);
    }

    [Fact]
    public void Disk_health_from_storage_status_and_smart()
    {
        Assert.Equal(StatusColor.Green, HealthEvaluator.DiskHealth([new("Samsung SSD", "SSD", 0, "OK", false)]).Status);
        Assert.Equal(StatusColor.Amber, HealthEvaluator.DiskHealth([new("WD Blue", "HDD", 1, "OK", null)]).Status);
        var red = HealthEvaluator.DiskHealth([new("WD Blue", "HDD", 0, "OK", true), new("SSD", "SSD", 0, "OK", true)]);
        Assert.Equal(StatusColor.Red, red.Status);
        Assert.Contains("SMART predicts failure", red.Detail);
        Assert.Null(HealthEvaluator.DiskHealth([new("Virtual", null, 5, null, null)]).Status);
        Assert.Null(HealthEvaluator.DiskHealth([]).Status);
    }

    [Fact]
    public void Pending_reboot()
    {
        Assert.Equal(StatusColor.Green, HealthEvaluator.PendingReboot(new(false, false, false, false)).Status);
        var renamesOnly = HealthEvaluator.PendingReboot(new(false, false, true, false));
        Assert.Equal(StatusColor.Green, renamesOnly.Status);
        Assert.Contains("usually harmless", renamesOnly.Detail);
        var wu = HealthEvaluator.PendingReboot(new(true, true, false, false));
        Assert.Equal(StatusColor.Amber, wu.Status);
        Assert.Equal("Yes: Windows servicing, Windows Update", wu.Value);
    }

    [Theory]
    [InlineData(10, StatusColor.Green)]
    [InlineData(40, StatusColor.Amber)]
    [InlineData(70, StatusColor.Red)]
    public void Last_update_age(int daysAgo, StatusColor expected) =>
        Assert.Equal(expected, HealthEvaluator.LastUpdate(TestData.Now.AddDays(-daysAgo), TestData.Now).Status);

    [Theory]
    [InlineData("11/12/2026", 2026, 11, 12)]
    [InlineData("3/5/2026", 2026, 3, 5)]
    [InlineData("20261001", 2026, 10, 1)]
    public void Qfe_dates(string raw, int y, int m, int d) =>
        Assert.Equal(new DateTime(y, m, d), HealthEvaluator.ParseQfeDate(raw)!.Value.Date);

    [Fact]
    public void Qfe_bad_dates_are_null()
    {
        Assert.Null(HealthEvaluator.ParseQfeDate(""));
        Assert.Null(HealthEvaluator.ParseQfeDate(null));
        Assert.Null(HealthEvaluator.ParseQfeDate("not a date"));
    }

    [Fact]
    public void Antivirus_states()
    {
        Assert.Equal(StatusColor.Green, HealthEvaluator.Antivirus(new(true, true, 0, "Normal"), []).Status);
        Assert.Equal(StatusColor.Amber, HealthEvaluator.Antivirus(new(true, true, 5, "Normal"), []).Status);
        Assert.Equal(StatusColor.Red, HealthEvaluator.Antivirus(new(true, true, 10, "Normal"), []).Status);

        // Defender passive, third-party AV active (Security Center state 0x41000 = on, up to date)
        var thirdParty = HealthEvaluator.Antivirus(new(false, false, null, "Passive Mode"), [HealthEvaluator.FromSecurityCenter("Bitdefender", 0x41000)]);
        Assert.Equal(StatusColor.Green, thirdParty.Status);
        Assert.StartsWith("Bitdefender on", thirdParty.Value);

        // Defender's own Security Center entry doesn't count as "another" AV.
        var none = HealthEvaluator.Antivirus(new(false, false, null, null), [HealthEvaluator.FromSecurityCenter("Windows Defender", 0x61100)]);
        Assert.Equal(StatusColor.Red, none.Status);

        Assert.Null(HealthEvaluator.Antivirus(null, []).Status);
    }

    [Theory]
    [InlineData(0x41000u, true, true)]   // on, up to date
    [InlineData(0x41010u, true, false)]  // on, out of date
    [InlineData(0x40000u, false, true)]  // off
    public void Security_center_product_state(uint state, bool enabled, bool upToDate)
    {
        var p = HealthEvaluator.FromSecurityCenter("AV", state);
        Assert.Equal(enabled, p.Enabled);
        Assert.Equal(upToDate, p.UpToDate);
    }

    [Theory]
    [InlineData(3, StatusColor.Green)]
    [InlineData(45, StatusColor.Amber)]
    [InlineData(120, StatusColor.Red)]
    public void Uptime(int days, StatusColor expected) =>
        Assert.Equal(expected, HealthEvaluator.Uptime(TimeSpan.FromDays(days)).Status);

    [Fact]
    public void Health_feeds_overall_status_top_issues_ticket_and_json()
    {
        var analyzer = new TriageAnalyzer(new RuleEngine(RuleSetLoader.LoadDefault()));
        HealthCheck[] health =
        [
            HealthEvaluator.FreeSpace(new VolumeInfo("C:", 500 * GB, 10 * GB)),
            HealthEvaluator.PendingReboot(new(false, false, false, false)),
            HealthCheck.Unknown("Antivirus", "Access denied"),
        ];
        var result = analyzer.Analyze([TestData.Event("Service Control Manager", 7000)], new MachineInfo { ComputerName = "PC" },
            TimeWindow.OneDay, TestData.Now, health: health);

        Assert.Equal(StatusColor.Red, result.OverallStatus); // event issues are only amber; free space is red
        Assert.StartsWith("Top issues: Free space C: 2% free", result.TopIssuesLine);

        var ticket = TicketSummaryBuilder.Build(result);
        Assert.Contains("Health:", ticket);
        Assert.Contains("[RED] Free space C: 2% free (10 GB of 500 GB)", ticket);
        Assert.Contains("[UNKNOWN] Antivirus: Unknown", ticket);
        Assert.Contains("\"name\": \"Free space C:\"", JsonReportBuilder.Build(result));
        Assert.Contains("<h2>Health</h2>", HtmlReportBuilder.Build(result));
    }

    [Fact]
    public void Unknown_health_never_changes_overall()
    {
        var analyzer = new TriageAnalyzer(new RuleEngine(RuleSetLoader.LoadDefault()));
        var result = analyzer.Analyze([], new MachineInfo { ComputerName = "PC" }, TimeWindow.OneDay, TestData.Now,
            health: [HealthCheck.Unknown("Antivirus", "x")]);
        Assert.Equal(StatusColor.Green, result.OverallStatus);
    }
}
