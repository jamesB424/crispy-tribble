using System.Buffers.Binary;
using System.Text;
using EventTriage.Core.Analysis;
using EventTriage.Core.Crashes;
using EventTriage.Core.Export;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Tests;

public class CrashTests
{
    private static readonly DateTime FileTime = new(2026, 11, 30, 9, 0, 0, DateTimeKind.Local);

    /// <summary>A 64-bit dump header ("PAGE" "DU64") with the fields we read.</summary>
    private static byte[] Header64(uint code, ulong[] p, uint dumpType = 4, DateTime? systemTime = null)
    {
        var h = new byte[MinidumpReader.HeaderBytes];
        Encoding.ASCII.GetBytes("PAGEDU64").CopyTo(h, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(0x38), code);
        for (var i = 0; i < 4; i++) BinaryPrimitives.WriteUInt64LittleEndian(h.AsSpan(0x40 + i * 8), p[i]);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(0xF98), dumpType);
        if (systemTime is DateTime t) BinaryPrimitives.WriteInt64LittleEndian(h.AsSpan(0xFA8), t.ToFileTimeUtc());
        return h;
    }

    [Fact]
    public void Reads_64_bit_dump_header()
    {
        var crashed = new DateTime(2026, 11, 29, 22, 15, 0, DateTimeKind.Local);
        var bytes = Header64(0x9F, [3, 0xFFFFB30F4A2C9060, 0xFFFFF80612A6F750, 0xFFFFB30F5B3E5A20], 4, crashed);
        var d = MinidumpReader.TryRead(new MemoryStream(bytes), @"C:\Windows\Minidump\112926-9718-01.dmp", FileTime, 2_400_000)!;

        Assert.Equal(0x9Fu, d.BugcheckCode);
        Assert.Equal("DRIVER_POWER_STATE_FAILURE", d.Stop.Name);
        Assert.Equal("0x0000009F DRIVER_POWER_STATE_FAILURE", d.StopText);
        Assert.Equal(0xFFFFB30F4A2C9060UL, d.Parameters[1]);
        Assert.StartsWith("0x3, 0xFFFFB30F4A2C9060", d.ParameterText);
        Assert.Equal("Small memory dump (minidump)", d.Kind);
        Assert.Equal(crashed, d.Time);
        Assert.Equal("112926-9718-01.dmp", d.FileName);
    }

    [Fact]
    public void Falls_back_to_file_time_when_header_time_is_missing_or_bogus()
    {
        var d = MinidumpReader.Parse(Header64(0x133, [1, 0x1E00, 0, 0], 8), "MEMORY.DMP", FileTime, 1)!;
        Assert.Equal(FileTime, d.Time);
        Assert.Equal("Kernel memory dump", d.Kind);

        var future = MinidumpReader.Parse(Header64(0x133, [0, 0, 0, 0], 8, DateTime.Now.AddYears(5)), "x.dmp", FileTime, 1)!;
        Assert.Equal(FileTime, future.Time);
    }

    [Fact]
    public void Reads_32_bit_header()
    {
        var h = new byte[0x1000];
        Encoding.ASCII.GetBytes("PAGEDUMP").CopyTo(h, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(0x20), 0xD1);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(0x24), 0x10);
        var d = MinidumpReader.Parse(h, "a.dmp", FileTime, 1)!;
        Assert.Equal("DRIVER_IRQL_NOT_LESS_OR_EQUAL", d.Stop.Name);
        Assert.Equal(0x10UL, d.Parameters[0]);
    }

    [Theory]
    [InlineData("MDMP")]       // user-mode minidump, not a blue screen
    [InlineData("")]
    [InlineData("PAGExxxx")]
    public void Rejects_non_kernel_dumps(string start)
    {
        var h = new byte[0x1000];
        Encoding.ASCII.GetBytes(start).CopyTo(h, 0);
        Assert.Null(MinidumpReader.Parse(h, "a.dmp", FileTime, 1));
        Assert.Null(MinidumpReader.Parse(new byte[10], "a.dmp", FileTime, 1));
    }

    [Fact]
    public void Short_file_still_parses_code_with_file_time()
    {
        var d = MinidumpReader.TryRead(new MemoryStream(Header64(0x3B, [0, 0, 0, 0])[..0x100]), "a.dmp", FileTime, 0x100)!;
        Assert.Equal("SYSTEM_SERVICE_EXCEPTION", d.Stop.Name);
        Assert.Equal(FileTime, d.Time);
    }

    [Fact]
    public void Stop_codes_have_names_meanings_and_fixes()
    {
        Assert.Equal("SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", StopCodes.Lookup(0x1000007E).Name); // _M variant
        Assert.Equal(0x1000007Eu, StopCodes.Lookup(0x1000007E).Code);
        Assert.Equal("WHEA_UNCORRECTABLE_ERROR", StopCodes.Lookup(0x124).Name);
        var unknown = StopCodes.Lookup(0xABC);
        Assert.Equal("UNKNOWN_STOP_CODE", unknown.Name);
        Assert.Contains("0xABC", unknown.Fix);
        foreach (var code in new uint[] { 0x0A, 0x1A, 0x3B, 0x50, 0x9F, 0xD1, 0xEF, 0x116, 0x133, 0x139 })
        {
            var s = StopCodes.Lookup(code);
            Assert.False(string.IsNullOrWhiteSpace(s.Meaning));
            Assert.False(string.IsNullOrWhiteSpace(s.Fix));
        }
    }

    private static CrashDumpInfo Dump(uint code, DateTime time) =>
        new($@"C:\Windows\Minidump\{time:MMddyy}-01.dmp", time, "Small memory dump (minidump)", code, [0, 0, 0, 0], 1);

    [Fact]
    public void Blue_screen_check()
    {
        Assert.Null(CrashEvaluator.BlueScreens(new CrashInsight { DumpsChecked = false, Notes = ["Crash dump folder: access denied"] }).Status);
        var none = CrashEvaluator.BlueScreens(new CrashInsight { DumpsChecked = true, OlderDumpCount = 2 });
        Assert.Equal(StatusColor.Green, none.Status);
        Assert.Contains("2 older", none.Detail);

        var red = CrashEvaluator.BlueScreens(new CrashInsight
        {
            DumpsChecked = true,
            Dumps = [Dump(0x9F, TestData.Now.AddDays(-2)), Dump(0x9F, TestData.Now.AddDays(-1)), Dump(0x133, TestData.Now.AddDays(-3))],
        });
        Assert.Equal(StatusColor.Red, red.Status);
        Assert.StartsWith("3 in window", red.Value);
        Assert.Contains("DRIVER_POWER_STATE_FAILURE x2", red.Detail);
        Assert.Contains("repeats", red.Detail);
        Assert.Equal(StopCodes.Lookup(0x9F).Fix, red.Fix);
    }

    [Theory]
    [InlineData(9.8, StatusColor.Green)]
    [InlineData(4.2, StatusColor.Amber)]
    [InlineData(1.3, StatusColor.Red)]
    public void Stability_index_thresholds(double index, StatusColor expected)
    {
        Assert.Equal(expected, CrashEvaluator.Stability(index).Status);
        Assert.Null(CrashEvaluator.Stability(null).Status);
    }

    [Fact]
    public void Reliability_records_become_changes()
    {
        var wu = ReliabilityParser.ToChange(TestData.Now, "Microsoft-Windows-WindowsUpdateClient", 19, null,
            "Installation Successful: Windows successfully installed the following update: 2026-11 Cumulative Update (KB5049999)\r\nmore");
        Assert.NotNull(wu);
        Assert.Equal("2026-11 Cumulative Update (KB5049999)", wu!.Product);
        Assert.Equal("Update installed", wu.Message);

        // Real Windows Server 2025 record: ProductName is set and repeated in the message.
        var defender = ReliabilityParser.ToChange(TestData.Now, "Microsoft-Windows-WindowsUpdateClient", 19,
            "Security Intelligence Update for Microsoft Defender Antivirus - KB2267602 (Version 1.463.593.0)",
            "Installation Successful: Windows successfully installed the following update: Security Intelligence Update for Microsoft Defender Antivirus - KB2267602 (Version 1.463.593.0)");
        Assert.Equal("Update installed", defender!.Message);
        Assert.Equal("Security Intelligence Update for Microsoft Defender Antivirus - KB2267602 (Version 1.463.593.0)", defender.Product);

        var msi = ReliabilityParser.ToChange(TestData.Now, "MsiInstaller", 11707, "Contoso VPN Client", "Product: Contoso VPN Client -- Installation completed successfully.");
        Assert.Equal("Contoso VPN Client", msi!.Product);
        Assert.StartsWith("Installed", msi.Message);

        Assert.Null(ReliabilityParser.ToChange(TestData.Now, "Application Error", 1000, "app.exe", "crash"));
        Assert.Equal(200, ReliabilityParser.Shorten(new string('x', 400))!.Length);
        Assert.Contains("SourceName = 'MsiInstaller'", ReliabilityParser.SourceFilter);
    }

    [Fact]
    public void Analyzer_adds_crash_checks_and_exports_show_dumps_and_changes()
    {
        var insight = new CrashInsight
        {
            DumpsChecked = true,
            StabilityChecked = true,
            StabilityIndex = 2.1,
            Dumps = [Dump(0xD1, TestData.Now.AddHours(-5))],
            Changes = [new ReliabilityChange(TestData.Now.AddHours(-30), "Contoso Wi-Fi Driver", "Microsoft-Windows-UserPnp", "Driver installed: Driver Management concluded...")],
        };
        var machine = new MachineInfo { ComputerName = "PC01", OsDescription = "Windows 11 Pro", OsBuild = "26100.1" };
        var result = new TriageAnalyzer(new RuleEngine(RuleSetLoader.LoadDefault()))
            .Analyze([], machine, TimeWindow.SevenDays, TestData.Now, crashes: insight);

        Assert.Equal(StatusColor.Red, result.OverallStatus);
        Assert.Contains(result.Health, h => h.Name == "Blue screens" && h.Status == StatusColor.Red);
        Assert.Contains(result.Health, h => h.Name == "Stability index" && h.Status == StatusColor.Red);
        Assert.Contains("Blue screens", result.TopIssuesLine);

        var text = TicketSummaryBuilder.Build(result);
        Assert.Contains("Crash dumps:", text);
        Assert.Contains("0x000000D1 DRIVER_IRQL_NOT_LESS_OR_EQUAL", text);
        Assert.Contains("Software changes in window", text);
        Assert.Contains("Contoso Wi-Fi Driver", text);

        var html = HtmlReportBuilder.Build(result);
        Assert.Contains("<h2>Crash dumps</h2>", html);
        Assert.Contains("Contoso Wi-Fi Driver", html);

        var json = System.Text.Json.JsonDocument.Parse(JsonReportBuilder.Build(result, false)).RootElement.GetProperty("crashes");
        Assert.Equal(2.1, json.GetProperty("stabilityIndex").GetDouble());
        Assert.Equal("DRIVER_IRQL_NOT_LESS_OR_EQUAL", json.GetProperty("dumps")[0].GetProperty("name").GetString());
        Assert.Equal(1, json.GetProperty("changes").GetArrayLength());
    }
}
