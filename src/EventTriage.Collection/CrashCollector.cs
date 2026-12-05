using System.Management;
using EventTriage.Core.Crashes;
using EventTriage.Core.Models;
using Microsoft.Win32;

namespace EventTriage.Collection;

/// <summary>
/// Reads crash dump headers (Minidump folder and MEMORY.DMP) and Reliability Monitor's stability index and
/// software changes. Remote computers: dumps via \\NAME\ADMIN$, Reliability via WMI. Never throws.
/// </summary>
public static class CrashCollector
{
    private const int MaxDumps = 50;

    public static CrashInsight Collect(string? computerName, TimeWindow window, DateTime now, CancellationToken ct = default)
    {
        var remote = CollectionRequest.IsRemoteName(computerName) ? computerName!.Trim() : null;
        var since = window.StartAt(now);
        var until = window.EndAt(now);
        var notes = new List<string>();

        var dumpsTask = Task.Run(() => Dumps(remote, notes), ct);
        var reliabilityTask = Task.Run(() => Reliability(remote ?? ".", since, notes), ct);
        Task.WaitAll([dumpsTask, reliabilityTask], ct);

        var (dumps, dumpsChecked) = dumpsTask.Result;
        var (index, changes, stabilityChecked) = reliabilityTask.Result;
        lock (notes)
        {
            return new CrashInsight
            {
                Dumps = dumps.Where(d => d.Time >= since && d.Time <= until).ToList(),
                OlderDumpCount = dumps.Count(d => d.Time < since),
                DumpsChecked = dumpsChecked,
                StabilityIndex = index,
                StabilityChecked = stabilityChecked,
                Changes = changes.Where(c => c.Time <= until).ToList(),
                Notes = notes.ToList(),
            };
        }
    }

    private static void Note(List<string> notes, string text)
    {
        lock (notes) notes.Add(text);
    }

    private static (List<CrashDumpInfo> Dumps, bool Checked) Dumps(string? remote, List<string> notes)
    {
        var (folder, memoryDump) = DumpLocations(remote);
        var files = new List<string>();
        var ok = false;
        try
        {
            if (Directory.Exists(folder))
                files.AddRange(new DirectoryInfo(folder).GetFiles("*.dmp")
                    .OrderByDescending(f => f.LastWriteTime).Take(MaxDumps).Select(f => f.FullName));
            ok = true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Note(notes, $"Crash dump folder {folder}: " + (ex is UnauthorizedAccessException ? "access denied (run as administrator)" : ex.Message));
        }
        try
        {
            if (File.Exists(memoryDump)) files.Add(memoryDump);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { }

        var dumps = new List<CrashDumpInfo>();
        foreach (var path in files)
        {
            try
            {
                if (MinidumpReader.TryRead(path) is { } d) dumps.Add(d);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                // Windows holds the dump open while writing it after a crash, and MEMORY.DMP needs admin.
                Note(notes, $"Crash dump {Path.GetFileName(path)}: " + (ex is UnauthorizedAccessException ? "access denied (run as administrator)" : ex.Message));
            }
        }
        return (dumps, ok);
    }

    /// <summary>Uses the configured dump paths locally (CrashControl), defaults on a remote computer.</summary>
    private static (string Folder, string MemoryDump) DumpLocations(string? remote)
    {
        if (remote is not null)
            return ($@"\\{remote}\ADMIN$\Minidump", $@"\\{remote}\ADMIN$\MEMORY.DMP");

        var windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string folder = Path.Combine(windir, "Minidump"), memory = Path.Combine(windir, "MEMORY.DMP");
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\CrashControl");
            if (key?.GetValue("MinidumpDir") is string md && md.Length > 0) folder = Environment.ExpandEnvironmentVariables(md);
            if (key?.GetValue("DumpFile") is string df && df.Length > 0) memory = Environment.ExpandEnvironmentVariables(df);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
        return (folder, memory);
    }

    private static (double? Index, List<ReliabilityChange> Changes, bool Checked) Reliability(string host, DateTime since, List<string> notes)
    {
        double? index = null;
        var changes = new List<ReliabilityChange>();
        var ok = false;
        try
        {
            // Hourly rows for ~4 weeks; the newest is the current index.
            var latest = HealthCollector.Query(host, @"root\cimv2", "SELECT SystemStabilityIndex, TimeGenerated FROM Win32_ReliabilityStabilityMetrics")
                .Select(o => (Time: (string?)o["TimeGenerated"], Index: o["SystemStabilityIndex"]))
                .Where(x => x.Time is not null && x.Index is not null)
                .MaxBy(x => x.Time, StringComparer.Ordinal); // DMTF strings sort chronologically
            if (latest.Index is not null) index = Math.Round(Convert.ToDouble(latest.Index), 1);
            ok = true;

            var dmtf = ManagementDateTimeConverter.ToDmtfDateTime(since);
            foreach (var o in HealthCollector.Query(host, @"root\cimv2",
                         $"SELECT TimeGenerated, SourceName, EventIdentifier, ProductName, Message FROM Win32_ReliabilityRecords WHERE TimeGenerated >= '{dmtf}' AND ({ReliabilityParser.SourceFilter})"))
            {
                if (o["TimeGenerated"] is not string t) continue;
                var change = ReliabilityParser.ToChange(ManagementDateTimeConverter.ToDateTime(t),
                    (string?)o["SourceName"], Convert.ToInt32(o["EventIdentifier"] ?? 0), (string?)o["ProductName"], (string?)o["Message"]);
                if (change is not null) changes.Add(change);
            }
        }
        catch (Exception ex) when (HealthCollector.IsWmiFailure(ex))
        {
            Note(notes, "Reliability Monitor: " + HealthCollector.Reason(ex));
        }
        return (index, changes.OrderByDescending(c => c.Time).ToList(), ok);
    }
}
