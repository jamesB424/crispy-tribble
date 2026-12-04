using System.Text;
using EventTriage.Collection;
using EventTriage.Core.Baselines;
using EventTriage.Core.Analysis;
using EventTriage.Core.Cli;
using EventTriage.Core.Export;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Cli;

/// <summary>
/// Headless EventTriage: scans, prints the ticket summary (or JSON/CSV/HTML) and returns an exit code
/// an RMM monitor can alert on. Progress and warnings go to stderr so stdout stays clean for parsing.
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        var options = CliOptions.Parse(args, out var error);
        if (options is null)
        {
            Console.Error.WriteLine(error);
            Console.Error.WriteLine();
            Console.Error.WriteLine(CliOptions.Usage);
            return CliOptions.ExitCodes.BadArguments;
        }
        if (options.ShowHelp)
        {
            Console.WriteLine(CliOptions.Usage);
            return 0;
        }

        void Info(string message)
        {
            if (!options.Quiet) Console.Error.WriteLine(message);
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        try
        {
            var rules = LoadRules(options, Info);
            var engine = new RuleEngine(rules);
            if (options.IsFleet)
                return await ScanFleet(options, engine, Info, cts.Token);
            var elevated = ElevationService.IsElevated();
            var request = new CollectionRequest
            {
                Window = options.Window,
                Engine = engine,
                ComputerName = options.ComputerName,
            };
            request = request with
            {
                IncludeSecurity = request.IsRemote || elevated,
                SecuritySkipReason = "not running as administrator",
            };
            if (!request.IncludeSecurity)
                Info("Note: not elevated, so the Security log (failed logons, lockouts) is skipped. Run as administrator to include it.");

            var target = request.IsRemote ? options.ComputerName!.Trim() : Environment.MachineName;
            Info($"Scanning {target}, {options.Window.Label.ToLowerInvariant()}...");

            var machineTask = Task.Run(() => request.IsRemote
                ? MachineInfoProvider.GetRemote(target)
                : MachineInfoProvider.GetLocal());

            var lastLine = "";
            var progress = new SyncProgress<CollectionProgress>(p =>
            {
                if (p.Message != lastLine) Info("  " + p.Message);
                lastLine = p.Message;
            });

            var healthTask = options.SkipHealth
                ? Task.FromResult<IReadOnlyList<EventTriage.Core.Health.HealthCheck>>([])
                : Task.Run(async () => HealthCollector.Collect(options.ComputerName, (await machineTask).Uptime, cts.Token));

            var crashTask = options.SkipHealth
                ? Task.FromResult<EventTriage.Core.Crashes.CrashInsight?>(null)
                : Task.Run<EventTriage.Core.Crashes.CrashInsight?>(() => CrashCollector.Collect(options.ComputerName, options.Window, DateTime.Now, cts.Token));

            var gpuTask = options.SkipHealth
                ? Task.FromResult<EventTriage.Core.Gpu.GpuInsight?>(null)
                : Task.Run<EventTriage.Core.Gpu.GpuInsight?>(() => GpuCollector.Collect(options.ComputerName, options.Window, DateTime.Now, cts.Token));

            var collected = await new EventLogCollector().CollectAsync(request, options.Quiet ? null : progress, cts.Token);
            var machine = await machineTask;
            if (!options.SkipHealth) Info("  Checking disk, update and antivirus health...");
            var health = await healthTask;
            var crashes = await crashTask;
            var gpu = await gpuTask;
            var result = new TriageAnalyzer(engine).Analyze(collected.Events, machine, options.Window, DateTime.Now, elevated, collected.LogStatuses, health, crashes, gpu);

            BaselineComparison? comparison = null;
            if (options.BaselinePath is { } baselinePath)
            {
                comparison = new BaselineComparison(Baseline.Load(baselinePath), result);
                Info(comparison.Headline);
            }

            var output = options.Format switch
            {
                OutputFormat.Json => JsonReportBuilder.Build(result, options.IncludeAllEvents, comparison),
                OutputFormat.Csv => CsvExporter.Build(result),
                OutputFormat.Html => HtmlReportBuilder.Build(result),
                _ => TicketSummaryBuilder.Build(result, comparison: comparison),
            };

            if (options.SaveBaselinePath is { } savePath)
            {
                Baseline.From(result).Save(savePath);
                Info($"Baseline saved to {Path.GetFullPath(savePath)}");
            }

            if (options.OutputPath is { } path)
            {
                var encoding = options.Format == OutputFormat.Csv ? new UTF8Encoding(true) : new UTF8Encoding(false);
                File.WriteAllText(path, output, encoding);
                Info($"Saved {Path.GetFullPath(path)}");
            }
            else
            {
                Console.Out.Write(output);
                Console.Out.Flush();
            }

            Info($"Overall: {TicketSummaryBuilder.StatusWord(result.OverallStatus)}. {result.TopIssuesLine}");
            return CliOptions.ExitCodes.For(result.OverallStatus, options.ExitZero);
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Cancelled.");
            return CliOptions.ExitCodes.ScanFailed;
        }
        catch (RemoteConnectionException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return CliOptions.ExitCodes.ScanFailed;
        }
        catch (AdLookupException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return CliOptions.ExitCodes.ScanFailed;
        }
        catch (RuleSetException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return CliOptions.ExitCodes.BadArguments;
        }
        catch (FormatException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return CliOptions.ExitCodes.BadArguments;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"File error: {ex.Message}");
            return CliOptions.ExitCodes.ScanFailed;
        }
    }

    /// <summary>Scans several computers and prints one red/amber/green table, worst first.</summary>
    private static async Task<int> ScanFleet(CliOptions options, RuleEngine engine, Action<string> info, CancellationToken ct)
    {
        var names = new List<string>(options.Computers);
        if (options.ComputersFile is { } file)
            names.AddRange(FleetReport.ParseComputerList(File.ReadAllText(file)));
        if (options.AdGroup is { } group)
        {
            info($"Reading AD group '{group}'...");
            var members = AdDirectory.ComputersInGroup(group);
            info($"  {members.Count} computer(s) in the group.");
            names.AddRange(members);
        }
        names = names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.Count == 0)
        {
            Console.Error.WriteLine("No computers to scan.");
            return CliOptions.ExitCodes.BadArguments;
        }

        info($"Scanning {names.Count} computer(s), {options.Window.Label.ToLowerInvariant()}, {options.Parallel} at a time...");
        var finished = 0;
        var gate = new object();
        var rows = await FleetScanner.ScanAsync(engine, names, options.Window, options.SkipHealth, options.Parallel, row =>
        {
            lock (gate)
            {
                finished++;
                info($"  [{finished}/{names.Count}] {row.Computer}: {row.StatusWord}" + (row.Failed ? $" ({row.Error})" : "") + $" in {row.Duration.TotalSeconds:0}s");
            }
        }, ct);
        var at = DateTime.Now;

        Dictionary<string, string>? links = null;
        if (options.ReportsDir is { } dir)
        {
            Directory.CreateDirectory(dir);
            links = new(StringComparer.OrdinalIgnoreCase);
            foreach (var r in rows.Where(r => r.Result is not null))
            {
                var fileName = $"EventTriage_{Safe(r.Computer)}_{at:yyyyMMdd_HHmm}.html";
                HtmlReportBuilder.Write(r.Result!, Path.Combine(dir, fileName));
                // Links in the table are relative to where the table is saved.
                var tableDir = options.OutputPath is { } o ? Path.GetDirectoryName(Path.GetFullPath(o))! : Directory.GetCurrentDirectory();
                links[r.Computer] = Path.GetRelativePath(tableDir, Path.Combine(Path.GetFullPath(dir), fileName)).Replace('\\', '/');
            }
            info($"Saved {links.Count} computer report(s) to {Path.GetFullPath(dir)}");
        }

        var output = options.Format switch
        {
            OutputFormat.Json => FleetReport.Json(rows, options.Window, at),
            OutputFormat.Csv => FleetReport.Csv(rows),
            OutputFormat.Html => FleetReport.Html(rows, options.Window, at, links),
            _ => FleetReport.Text(rows, options.Window, at),
        };
        if (options.OutputPath is { } path)
        {
            File.WriteAllText(path, output, options.Format == OutputFormat.Csv ? new UTF8Encoding(true) : new UTF8Encoding(false));
            info($"Saved {Path.GetFullPath(path)}");
        }
        else
        {
            Console.Out.Write(output);
            Console.Out.Flush();
        }

        info(FleetReport.Counts(rows));
        return FleetReport.Overall(rows) is StatusColor worst ? CliOptions.ExitCodes.For(worst, options.ExitZero) : CliOptions.ExitCodes.ScanFailed;
    }

    private static string Safe(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == '.' ? '_' : c));

    /// <summary>--rules must be valid; otherwise use rules.json beside the exe, falling back to the built-in set.</summary>
    private static RuleSet LoadRules(CliOptions options, Action<string> info)
    {
        if (options.RulesPath is { } explicitPath)
            return RuleSetLoader.LoadFile(explicitPath);

        var besideExe = Path.Combine(AppContext.BaseDirectory, RuleSetLoader.DefaultFileName);
        if (!File.Exists(besideExe))
            return RuleSetLoader.LoadDefault();

        var set = RuleSetLoader.LoadOrDefault(besideExe, out var warning);
        if (warning is not null) info("Warning: " + warning);
        return set;
    }

    /// <summary>Progress&lt;T&gt; posts to the thread pool; console output should stay in order, so report inline.</summary>
    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
