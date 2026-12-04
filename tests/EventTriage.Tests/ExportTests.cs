using EventTriage.Core.Analysis;
using EventTriage.Core.Export;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Tests;

public class ExportTests
{
    private static TriageResult Sample(IReadOnlyList<LogCollectionStatus>? statuses = null)
    {
        var analyzer = new TriageAnalyzer(new RuleEngine(RuleSetLoader.LoadDefault()));
        var machine = new MachineInfo
        {
            ComputerName = "PC01", OsDescription = "Windows 11 Pro 23H2", OsBuild = "22631.4460",
            Uptime = new TimeSpan(2, 3, 15, 0), LastBoot = TestData.Now.AddDays(-2),
        };
        return analyzer.Analyze(
        [
            TestData.Event("disk", 7, time: TestData.Now.AddHours(-2)),
            TestData.FailedLogon(),
            TestData.Event("Other <Provider>", 1, message: "Line one, with \"quotes\"\r\nLine two"),
        ], machine, TimeWindow.OneDay, TestData.Now, false, statuses);
    }

    [Fact]
    public void Ticket_summary_has_machine_facts_and_issues()
    {
        var text = TicketSummaryBuilder.Build(Sample([new LogCollectionStatus("Security", LogOutcome.Skipped, 0, "not running as administrator")]));
        Assert.Contains("Computer:    PC01", text);
        Assert.Contains("Windows 11 Pro 23H2 (build 22631.4460)", text);
        Assert.Contains("Uptime:      2d 3h 15m", text);
        Assert.Contains("Time window: Last 24 hours", text);
        Assert.Contains("[RED] Disk / storage: 1 event(s), last seen 2026-12-03 10:00:00", text);
        Assert.Contains("Bad block on disk: 1x", text);
        Assert.Contains(@"CONTOSO\jsmith", text);
        Assert.Contains("Other Critical/Error events not matching a known rule: 1", text);
        Assert.Contains("Note: Security log skipped (not running as administrator)", text);
    }

    [Fact]
    public void Ticket_summary_when_clean()
    {
        var analyzer = new TriageAnalyzer(new RuleEngine(RuleSetLoader.LoadDefault()));
        var result = analyzer.Analyze([], new MachineInfo { ComputerName = "PC02" }, TimeWindow.OneHour, TestData.Now);
        var text = TicketSummaryBuilder.Build(result);
        Assert.Contains("No known issues flagged.", text);
        Assert.Contains("Uptime:      Unknown", text);
    }

    [Fact]
    public void Csv_has_header_and_quotes_multiline_messages()
    {
        var csv = CsvExporter.Build(Sample());
        var lines = csv.Split("\r\n");
        Assert.Equal(string.Join(",", CsvExporter.Header), lines[0]);
        Assert.Contains("\"Line one, with \"\"quotes\"\"\r\nLine two\"", csv);
        Assert.Contains("Disk / storage,Critical,Bad block on disk", csv);
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("=cmd|' /C calc'!A0", "'=cmd|' /C calc'!A0")]
    [InlineData("-5", "-5")]
    [InlineData(null, "")]
    public void Csv_escape(string? input, string expected) => Assert.Equal(expected, CsvExporter.Escape(input));

    [Fact]
    public void Html_is_standalone_and_encoded()
    {
        var html = HtmlReportBuilder.Build(Sample());
        Assert.StartsWith("<!DOCTYPE html>", html);
        Assert.Contains("Other &lt;Provider&gt;", html);
        Assert.DoesNotContain("<Provider>", html);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("http://", html);
        Assert.Contains("Bad block on disk", html);
    }

    [Theory]
    [InlineData(0, 0, 5, "5m")]
    [InlineData(0, 3, 5, "3h 5m")]
    [InlineData(4, 0, 0, "4d 0h 0m")]
    public void Duration_format(int d, int h, int m, string expected) =>
        Assert.Equal(expected, Format.Duration(new TimeSpan(d, h, m, 0)));
}
