using EventTriage.Collection;
using EventTriage.Core.Analysis;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;
using Xunit.Abstractions;

namespace EventTriage.SmokeTests;

/// <summary>Reads the real local event logs with EventLogReader.</summary>
public class CollectorSmokeTests(ITestOutputHelper output)
{
    private static readonly RuleEngine Engine = new(RuleSetLoader.LoadDefault());

    private static async Task<CollectionResult> CollectAsync(TimeWindow window, bool includeSecurity) =>
        await new EventLogCollector().CollectAsync(new CollectionRequest
        {
            Window = window,
            Engine = Engine,
            IncludeSecurity = includeSecurity,
        }, null, CancellationToken.None);

    [SmokeFact]
    public async Task Reads_system_and_application_logs()
    {
        SyntheticEvents.EnsureWritten();
        var result = await CollectAsync(TimeWindow.OneHour, includeSecurity: false);

        foreach (var s in result.LogStatuses)
            output.WriteLine($"{s.LogName}: {s.Outcome} {s.EventCount} events {s.Message}");

        Assert.Equal(LogOutcome.Success, result.LogStatuses.Single(s => s.LogName == "System").Outcome);
        Assert.Equal(LogOutcome.Success, result.LogStatuses.Single(s => s.LogName == "Application").Outcome);
        Assert.Equal(LogOutcome.Skipped, result.LogStatuses.Single(s => s.LogName == "Security").Outcome);

        var crash = result.Events.FirstOrDefault(e => e.ProviderName == "Application Error" && e.EventId == 1000 && e.Message.Contains("EventTriageSmoke"));
        Assert.NotNull(crash);
        Assert.Equal(EventLevelKind.Error, crash!.Level);
        Assert.Contains("<EventID", crash.Xml);
        Assert.Equal("App crashes / hangs", Engine.Match(crash)?.Category);
    }

    [SmokeFact]
    public async Task Reads_a_saved_evtx_file()
    {
        SyntheticEvents.EnsureWritten();
        var path = SavedLogs.Export("Application");
        var result = await Scanner.ScanAsync(Engine, new ScanRequest { Files = [path] }, null, CancellationToken.None);
        output.WriteLine($"{result.Window.Label}: {result.Events.Count} events from {result.Machine.ComputerName}");
        foreach (var s in result.LogStatuses) output.WriteLine($"{s.LogName}: {s.Outcome} {s.EventCount} {s.Message}");

        Assert.True(result.Machine.IsFromFile);
        Assert.True(result.Window.IsFromFile);
        Assert.Equal(Environment.MachineName, result.Machine.ComputerName, ignoreCase: true);
        var crash = Assert.Single(result.Events, e => e.ProviderName == "Application Error" && e.Message.Contains("EventTriageSmoke") &&
                                                      e.TimeCreated > DateTime.Now.AddHours(-1));
        Assert.Equal("Application", crash.LogName);
        Assert.Equal("App crashes / hangs", crash.Flag?.Category);
    }

    [SmokeFact]
    public async Task Custom_range_in_the_past_excludes_today()
    {
        SyntheticEvents.EnsureWritten();
        var window = TimeWindow.Between(DateTime.Today.AddDays(-3), DateTime.Today.AddDays(-1), DateTime.Now);
        var result = await CollectAsync(window, includeSecurity: false);
        output.WriteLine($"{window.Label}: {result.Events.Count} events");
        Assert.DoesNotContain(result.Events, e => e.TimeCreated >= DateTime.Today);
        Assert.DoesNotContain(result.Events, e => e.Message.Contains("EventTriageSmoke") && e.TimeCreated > DateTime.Now.AddHours(-1));
    }

    [SmokeFact]
    public async Task Since_last_boot_resolves_on_a_real_pc()
    {
        var result = await Scanner.ScanAsync(Engine, new ScanRequest { Window = TimeWindow.SinceBoot, SkipHealth = true }, null, CancellationToken.None);
        output.WriteLine(result.Window.Label);
        Assert.StartsWith("Since last boot (", result.Window.Label);
    }

    [SmokeFact]
    public async Task Elevation_matches_security_log_access()
    {
        var elevated = ElevationService.IsElevated();
        output.WriteLine($"Elevated: {elevated}");
        var result = await CollectAsync(TimeWindow.OneHour, includeSecurity: true);
        var security = result.LogStatuses.Single(s => s.LogName == "Security");
        output.WriteLine($"Security: {security.Outcome} {security.EventCount} {security.Message}");
        Assert.Equal(elevated ? LogOutcome.Success : LogOutcome.AccessDenied, security.Outcome);
    }

    [SmokeFact]
    public async Task Failed_logon_is_parsed_from_real_4625()
    {
        if (!ElevationService.IsElevated()) return; // Security log needs admin
        SyntheticEvents.EnsureWritten();
        var result = await CollectAsync(TimeWindow.OneHour, includeSecurity: true);
        var analyzer = new TriageAnalyzer(Engine);
        var triage = analyzer.Analyze(result.Events, MachineInfoProvider.GetLocal(), TimeWindow.OneHour, DateTime.Now, true, result.LogStatuses);

        var logons = triage.Events.Where(e => e.EventId == 4625).ToList();
        output.WriteLine($"4625 events: {logons.Count}");
        foreach (var e in logons.Take(5)) output.WriteLine($"  {e.Level} {e.Flag?.Details}");

        var ours = logons.FirstOrDefault(e => e.Flag?.Details?.Contains("eventtriage-smoke-nobody", StringComparison.OrdinalIgnoreCase) == true);
        Assert.NotNull(ours); // requires "Audit Logon: Failure", on by default on Windows Server
        Assert.Equal(EventLevelKind.AuditFailure, ours!.Level);
        Assert.Contains("logon type 3 (Network)", ours.Flag!.Details);
    }

    [SmokeFact]
    public async Task Thirty_day_window_and_cancellation_work()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new EventLogCollector().CollectAsync(new CollectionRequest { Window = TimeWindow.ThirtyDays, Engine = Engine }, null, cts.Token));

        var result = await CollectAsync(TimeWindow.ThirtyDays, includeSecurity: false);
        output.WriteLine($"30 day window: {result.Events.Count} events");
        Assert.All(result.LogStatuses.Where(s => s.LogName != "Security"), s => Assert.Equal(LogOutcome.Success, s.Outcome));
    }

    [SmokeFact]
    public async Task Unreachable_remote_computer_gives_friendly_error()
    {
        var ex = await Assert.ThrowsAsync<RemoteConnectionException>(() =>
            new EventLogCollector().CollectAsync(new CollectionRequest
            {
                Window = TimeWindow.OneHour,
                Engine = Engine,
                ComputerName = "eventtriage-no-such-host",
            }, null, CancellationToken.None));
        output.WriteLine(ex.Message);
        Assert.Contains("eventtriage-no-such-host", ex.Message);
    }

    [SmokeFact]
    public void Health_checks_run_on_real_windows()
    {
        var checks = HealthCollector.Collect(null, MachineInfoProvider.GetLocal().Uptime);
        foreach (var c in checks) output.WriteLine($"{c.Name}: {c.StatusWord} | {c.Value} | {c.Detail}");
        Assert.Contains(checks, c => c.Name.StartsWith("Free space") && c.Status is not null);
        Assert.Contains(checks, c => c.Name == "Pending reboot" && c.Status is not null);
        Assert.Contains(checks, c => c.Name == "Last Windows update");
        Assert.Contains(checks, c => c.Name == "Antivirus");
        Assert.Contains(checks, c => c.Name == "Disk health (SMART)");
    }

    [SmokeFact]
    public void Crash_insight_runs_on_real_windows()
    {
        var insight = CrashCollector.Collect(null, TimeWindow.ThirtyDays, DateTime.Now);
        output.WriteLine($"Dumps checked={insight.DumpsChecked} in window={insight.Dumps.Count} older={insight.OlderDumpCount}");
        output.WriteLine($"Stability checked={insight.StabilityChecked} index={insight.StabilityIndex} changes={insight.Changes.Count}");
        foreach (var c in insight.Changes.Take(10)) output.WriteLine("  " + c.Text);
        foreach (var n in insight.Notes) output.WriteLine("  Note: " + n);
        var checks = EventTriage.Core.Crashes.CrashEvaluator.Checks(insight);
        Assert.Contains(checks, c => c.Name == "Blue screens");
    }

    [SmokeFact]
    public void Gpu_insight_runs_on_real_windows()
    {
        var gpu = GpuCollector.Collect(null, TimeWindow.ThirtyDays, DateTime.Now);
        foreach (var a in gpu.Adapters) output.WriteLine($"Adapter: {a.Text} | vendor {a.Vendor} | problem {a.ProblemCode}");
        output.WriteLine($"Live dumps in window={gpu.LiveDumps.Count} older={gpu.OlderLiveDumpCount}");
        output.WriteLine($"Vendor files={gpu.VendorLogs.Count} searched={string.Join("; ", gpu.SearchedFolders)}");
        foreach (var n in gpu.Notes) output.WriteLine("  Note: " + n);
        Assert.True(gpu.AdaptersChecked);
        Assert.NotEmpty(gpu.Adapters);
        var checks = EventTriage.Core.Gpu.GpuEvaluator.Checks(gpu, DateTime.Now);
        Assert.Contains(checks, c => c.Name == "GPU driver");
    }

    [SmokeFact]
    public void Machine_info_is_populated()
    {
        var info = MachineInfoProvider.GetLocal();
        output.WriteLine($"{info.ComputerName} | {info.OsDescription} | {info.OsBuild} | up {info.Uptime}");
        Assert.Equal(Environment.MachineName, info.ComputerName);
        Assert.NotEqual("Unknown", info.OsBuild);
        Assert.NotNull(info.Uptime);
    }
}
