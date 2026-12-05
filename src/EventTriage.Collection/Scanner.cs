using EventTriage.Core.Analysis;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Collection;

/// <summary>What to scan: a computer (blank for this one) over a window, or saved .evtx files.</summary>
public sealed record ScanRequest
{
    public string? ComputerName { get; init; }
    public TimeWindow Window { get; init; } = TimeWindow.OneDay;

    /// <summary>Skip health checks, crash dumps and graphics (faster; the several-PCs scan can ask for this).</summary>
    public bool SkipHealth { get; init; }

    /// <summary>Saved .evtx files to read instead of a live computer.</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>Whether this process runs elevated (decides whether the local Security log is read).</summary>
    public bool? IsElevated { get; init; }
}

/// <summary>One complete scan of one computer: event logs, machine info, health, crash dumps and graphics, analysed.</summary>
public static class Scanner
{
    public static Task<TriageResult> ScanAsync(
        RuleEngine engine, string? computerName, TimeWindow window, bool skipHealth,
        IProgress<CollectionProgress>? progress, CancellationToken ct) =>
        ScanAsync(engine, new ScanRequest { ComputerName = computerName, Window = window, SkipHealth = skipHealth }, progress, ct);

    /// <param name="step">Called with a short message as each stage finishes, for a progress display.</param>
    public static async Task<TriageResult> ScanAsync(
        RuleEngine engine, ScanRequest scan, IProgress<CollectionProgress>? progress, CancellationToken ct, Action<string>? step = null,
        IEventCollector? collector = null)
    {
        collector ??= new EventLogCollector();
        if (scan.Files.Count > 0) return await ScanFilesAsync(engine, scan.Files, collector, progress, ct, step);

        var elevated = scan.IsElevated ?? ElevationService.IsElevated();
        var computer = CollectionRequest.IsRemoteName(scan.ComputerName) ? scan.ComputerName!.Trim() : null;
        var window = scan.Window;
        var skipHealth = scan.SkipHealth;

        var machineTask = Task.Run(() => computer is not null ? MachineInfoProvider.GetRemote(computer) : MachineInfoProvider.GetLocal(), ct);
        if (window.NeedsResolving)
            window = window.ResolveBoot((await machineTask).LastBoot, DateTime.Now);

        var request = new CollectionRequest { Window = window, Engine = engine, ComputerName = computer };
        request = request with
        {
            IncludeSecurity = request.IsRemote || elevated,
            SecuritySkipReason = "not running as administrator",
        };

        var healthTask = skipHealth
            ? Task.FromResult<IReadOnlyList<EventTriage.Core.Health.HealthCheck>>([])
            : Task.Run(async () => HealthCollector.Collect(computer, (await machineTask).Uptime, ct), ct);
        var crashTask = skipHealth
            ? Task.FromResult<EventTriage.Core.Crashes.CrashInsight?>(null)
            : Task.Run<EventTriage.Core.Crashes.CrashInsight?>(() => CrashCollector.Collect(computer, window, DateTime.Now, ct), ct);
        var gpuTask = skipHealth
            ? Task.FromResult<EventTriage.Core.Gpu.GpuInsight?>(null)
            : Task.Run<EventTriage.Core.Gpu.GpuInsight?>(() => GpuCollector.Collect(computer, window, DateTime.Now, ct), ct);

        var collected = await collector.CollectAsync(request, progress, ct);
        step?.Invoke($"Read {collected.Events.Count:N0} events");
        var machine = await machineTask;
        var health = await healthTask;
        if (!skipHealth) step?.Invoke("Checked disk, update and antivirus health");
        var crashes = await crashTask;
        if (!skipHealth) step?.Invoke("Read crash dumps and Reliability Monitor");
        var gpu = await gpuTask;
        if (!skipHealth) step?.Invoke("Checked graphics driver and logs");
        var result = await Task.Run(() => new TriageAnalyzer(engine).Analyze(collected.Events, machine, window, DateTime.Now, elevated, collected.LogStatuses, health, crashes, gpu), ct);
        step?.Invoke("Analysed");
        return result;
    }

    /// <summary>Saved .evtx files: no health checks (they describe this PC, not the one the logs came from).</summary>
    private static async Task<TriageResult> ScanFilesAsync(RuleEngine engine, IReadOnlyList<string> files, IEventCollector collector,
        IProgress<CollectionProgress>? progress, CancellationToken ct, Action<string>? step)
    {
        var request = new CollectionRequest { Window = TimeWindow.OneDay, Engine = engine, Files = files, IncludeSecurity = true };
        var collected = await collector.CollectAsync(request, progress, ct);
        step?.Invoke($"Read {collected.Events.Count:N0} events from {files.Count} file(s)");
        var now = DateTime.Now;
        var times = collected.Events.Select(e => e.TimeCreated).Where(t => t > DateTime.MinValue).ToList();
        var window = TimeWindow.ForFiles(files.Select(Path.GetFileName).Select(n => n ?? "").ToList(),
            times.Count > 0 ? times.Min() : null, times.Count > 0 ? times.Max() : null, now);
        var machine = MachineForFiles(collected.Events);
        return await Task.Run(() => new TriageAnalyzer(engine).Analyze(collected.Events, machine, window, now, true, collected.LogStatuses), ct);
    }

    /// <summary>The computer the logs came from: the most common Computer field in the file.</summary>
    public static MachineInfo MachineForFiles(IReadOnlyList<TriageEvent> events)
    {
        var name = events.Select(e => e.MachineName).Where(n => !string.IsNullOrWhiteSpace(n))
            .GroupBy(n => n, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
        var boot = events.Where(e => e.EventId == 12 && e.ProviderName.Contains("Kernel-General", StringComparison.OrdinalIgnoreCase))
            .Select(e => (DateTime?)e.TimeCreated).Max();
        return new MachineInfo
        {
            ComputerName = string.IsNullOrWhiteSpace(name) ? "Saved log" : name.Split('.')[0].ToUpperInvariant(),
            OsDescription = "From a saved event log file",
            OsBuild = "Unknown",
            LastBoot = boot,
            IsRemote = true,
            IsFromFile = true,
        };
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
