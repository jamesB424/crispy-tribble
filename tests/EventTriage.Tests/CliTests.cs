using System.Text.Json;
using EventTriage.Core.Analysis;
using EventTriage.Core.Cli;
using EventTriage.Core.Export;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Tests;

public class CliTests
{
    [Fact]
    public void Defaults()
    {
        var o = CliOptions.Parse([], out var error)!;
        Assert.Null(error);
        Assert.Equal(TimeWindow.OneDay, o.Window);
        Assert.Equal(OutputFormat.Text, o.Format);
        Assert.Null(o.ComputerName);
    }

    [Fact]
    public void Parses_all_options()
    {
        var o = CliOptions.Parse(["-c", "PC02", "--window", "7d", "-f", "JSON", "-o", @"C:\out.json", "-r", "my.json", "--all-events", "--exit-zero", "-q"], out _)!;
        Assert.Equal("PC02", o.ComputerName);
        Assert.Equal(TimeWindow.SevenDays, o.Window);
        Assert.Equal(OutputFormat.Json, o.Format);
        Assert.Equal(@"C:\out.json", o.OutputPath);
        Assert.Equal("my.json", o.RulesPath);
        Assert.True(o.IncludeAllEvents && o.ExitZero && o.Quiet);
    }

    [Theory]
    [InlineData("--window", "2h")]
    [InlineData("--format", "xml")]
    [InlineData("--computer")]
    [InlineData("--bogus")]
    [InlineData("-o", "--quiet")]
    public void Rejects_bad_arguments(params string[] args)
    {
        Assert.Null(CliOptions.Parse(args, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData(StatusColor.Green, false, 0)]
    [InlineData(StatusColor.Amber, false, 1)]
    [InlineData(StatusColor.Red, false, 2)]
    [InlineData(StatusColor.Red, true, 0)]
    public void Exit_codes(StatusColor status, bool exitZero, int expected) =>
        Assert.Equal(expected, CliOptions.ExitCodes.For(status, exitZero));

    [Fact]
    public void Json_report_is_valid_and_has_key_fields()
    {
        var analyzer = new TriageAnalyzer(new RuleEngine(RuleSetLoader.LoadDefault()));
        var result = analyzer.Analyze(
        [
            TestData.Event("disk", 7),
            TestData.FailedLogon(),
            TestData.Event("Other", 1),
            TestData.Event("Microsoft-Windows-DistributedCOM", 10016),
        ], new MachineInfo { ComputerName = "PC01", Uptime = TimeSpan.FromMinutes(90) }, TimeWindow.OneDay, TestData.Now);

        using var flaggedOnly = JsonDocument.Parse(JsonReportBuilder.Build(result));
        var root = flaggedOnly.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("PC01", root.GetProperty("computer").GetString());
        Assert.Equal("Red", root.GetProperty("overall").GetString());
        Assert.Equal(90, root.GetProperty("uptimeMinutes").GetInt64());
        Assert.Equal(1, root.GetProperty("unmatchedCount").GetInt32());
        Assert.Equal(1, root.GetProperty("harmlessHidden").GetInt32());
        Assert.Equal(2, root.GetProperty("events").GetArrayLength()); // flagged only
        var disk = root.GetProperty("categories").EnumerateArray().First(c => c.GetProperty("category").GetString() == "Disk / storage");
        Assert.Equal("Red", disk.GetProperty("status").GetString());
        var logon = root.GetProperty("events").EnumerateArray().First(e => e.GetProperty("eventId").GetInt32() == 4625);
        Assert.StartsWith(@"Account CONTOSO\jsmith", logon.GetProperty("details").GetString());

        using var all = JsonDocument.Parse(JsonReportBuilder.Build(result, includeAllEvents: true));
        Assert.Equal(4, all.RootElement.GetProperty("events").GetArrayLength());
    }
}
