using EventTriage.Core.Analysis;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Collection;

/// <summary>One complete scan of one computer: event logs, machine info, health, crash dumps and graphics, analysed.</summary>
public static class Scanner
{
    public static async Task<TriageResult> ScanAsync(
        RuleEngine engine, string? computerName, TimeWindow window, bool skipHealth,
        IProgress<CollectionProgress>? progress, CancellationToken ct)
    {
        var elevated = ElevationService.IsElevated();
        var request = new CollectionRequest { Window = window, Engine = engine, ComputerName = computerName };
        request = request with
        {
            IncludeSecurity = request.IsRemote || elevated,
            SecuritySkipReason = "not running as administrator",
        };
        var computer = request.IsRemote ? computerName!.Trim() : null;

        var machineTask = Task.Run(() => computer is not null ? MachineInfoProvider.GetRemote(computer) : MachineInfoProvider.GetLocal(), ct);
        var healthTask = skipHealth
            ? Task.FromResult<IReadOnlyList<EventTriage.Core.Health.HealthCheck>>([])
            : Task.Run(async () => HealthCollector.Collect(computer, (await machineTask).Uptime, ct), ct);
        var crashTask = skipHealth
            ? Task.FromResult<EventTriage.Core.Crashes.CrashInsight?>(null)
            : Task.Run<EventTriage.Core.Crashes.CrashInsight?>(() => CrashCollector.Collect(computer, window, DateTime.Now, ct), ct);
        var gpuTask = skipHealth
            ? Task.FromResult<EventTriage.Core.Gpu.GpuInsight?>(null)
            : Task.Run<EventTriage.Core.Gpu.GpuInsight?>(() => GpuCollector.Collect(computer, window, DateTime.Now, ct), ct);

        var collected = await new EventLogCollector().CollectAsync(request, progress, ct);
        var machine = await machineTask;
        var health = await healthTask;
        var crashes = await crashTask;
        var gpu = await gpuTask;
        return new TriageAnalyzer(engine).Analyze(collected.Events, machine, window, DateTime.Now, elevated, collected.LogStatuses, health, crashes, gpu);
    }
}

/// <summary>Scans several computers a few at a time and reports each as it finishes.</summary>
public static class FleetScanner
{
    public const int DefaultParallel = 4;

    public static async Task<IReadOnlyList<FleetRow>> ScanAsync(
        RuleEngine engine, IReadOnlyList<string> computers, TimeWindow window, bool skipHealth,
        int parallel, Action<FleetRow>? done, CancellationToken ct)
    {
        var rows = new FleetRow[computers.Count];
        using var gate = new SemaphoreSlim(Math.Clamp(parallel, 1, 32));
        var tasks = computers.Select(async (name, i) =>
        {
            await gate.WaitAsync(ct);
            var started = DateTime.UtcNow;
            try
            {
                var result = await Scanner.ScanAsync(engine, name, window, skipHealth, null, ct);
                rows[i] = new FleetRow(name, result, null, DateTime.UtcNow - started);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // One unreachable PC mustn't stop the rest of the scan.
                rows[i] = new FleetRow(name, null, Describe(ex), DateTime.UtcNow - started);
            }
            finally
            {
                gate.Release();
            }
            done?.Invoke(rows[i]);
        }).ToList();
        await Task.WhenAll(tasks);
        return rows;
    }

    private static string Describe(Exception ex) => ex switch
    {
        RemoteConnectionException => ex.Message,
        UnauthorizedAccessException => "Access denied. Your account needs to be a local administrator there.",
        _ => $"{ex.GetType().Name}: {ex.Message}",
    };
}
