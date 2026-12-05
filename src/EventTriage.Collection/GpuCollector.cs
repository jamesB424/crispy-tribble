using System.Management;
using EventTriage.Core.Crashes;
using EventTriage.Core.Gpu;
using EventTriage.Core.Models;

namespace EventTriage.Collection;

/// <summary>
/// Display adapters (WMI), live kernel dumps (C:\Windows\LiveKernelReports) and AMD/NVIDIA log files.
/// Remote computers are reached through the ADMIN$ and C$ shares. Never throws.
/// </summary>
public static class GpuCollector
{
    private const int MaxLiveDumps = 100;
    private const int MaxVendorFiles = 400;
    private const int MaxReportedFiles = 12;
    private const long TailBytes = 2 * 1024 * 1024;

    /// <summary>
    /// Log files that aren't the driver: NVIDIA's nvtopps (performance tuning / optimal settings service) logs
    /// "ERROR!" for laptops and cards it can't tune, which says nothing about driver health.
    /// </summary>
    private static readonly string[] SkipFilePrefixes = ["nvtopps"];

    /// <summary>Folders under these names are caches, not logs.</summary>
    private static readonly string[] SkipDirectories = ["DXCache", "GLCache", "NV_Cache", "ShaderCache", "DxcCache", "VkCache", "Cache", "CefCache", "GPUCache", "Code Cache", "Downloader", "Installer2", "Packages"];

    public static GpuInsight Collect(string? computerName, TimeWindow window, DateTime now, CancellationToken ct = default)
    {
        var remote = CollectionRequest.IsRemoteName(computerName) ? computerName!.Trim() : null;
        var since = window.StartAt(now);
        var until = window.EndAt(now);
        var notes = new List<string>();

        var adaptersTask = Task.Run(() => Adapters(remote ?? ".", notes), ct);
        var liveTask = Task.Run(() => LiveDumps(remote, notes), ct);
        var adapters = adaptersTask.Result;
        var vendors = adapters.adapters.Select(a => a.Vendor).ToHashSet();
        var logsTask = Task.Run(() => VendorLogs(remote, vendors, since, notes, ct), ct);
        Task.WaitAll([liveTask, logsTask], ct);

        var live = liveTask.Result;
        var (logs, searched) = logsTask.Result;
        lock (notes)
        {
            return new GpuInsight
            {
                Adapters = adapters.adapters,
                AdaptersChecked = adapters.ok,
                LiveDumps = live.Where(d => d.Dump.Time >= since && d.Dump.Time <= until).OrderByDescending(d => d.Dump.Time).ToList(),
                OlderLiveDumpCount = live.Count(d => d.Dump.Time < since),
                VendorLogs = logs,
                SearchedFolders = searched,
                Notes = notes.ToList(),
            };
        }
    }

    private static void Note(List<string> notes, string text)
    {
        lock (notes) notes.Add(text);
    }

    private static (List<GpuAdapter> adapters, bool ok) Adapters(string host, List<string> notes)
    {
        try
        {
            var list = HealthCollector.Query(host, @"root\cimv2",
                    "SELECT Name, DriverVersion, DriverDate, ConfigManagerErrorCode, PNPDeviceID FROM Win32_VideoController")
                .Select(o => new GpuAdapter(
                    ((string?)o["Name"] ?? "Unknown display adapter").Trim(),
                    (string?)o["DriverVersion"],
                    o["DriverDate"] is string d && d.Length >= 14 ? SafeDmtf(d) : null,
                    o["ConfigManagerErrorCode"] is null ? null : Convert.ToInt32(o["ConfigManagerErrorCode"]),
                    (string?)o["PNPDeviceID"]))
                .ToList();
            return (list, true);
        }
        catch (Exception ex) when (HealthCollector.IsWmiFailure(ex))
        {
            Note(notes, "Display adapters: " + HealthCollector.Reason(ex));
            return ([], false);
        }

        static DateTime? SafeDmtf(string d)
        {
            try
            {
                return ManagementDateTimeConverter.ToDateTime(d).Date;
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or ArgumentOutOfRangeException)
            {
                return null;
            }
        }
    }

    private static List<LiveDump> LiveDumps(string? remote, List<string> notes)
    {
        var root = remote is null
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "LiveKernelReports")
            : $@"\\{remote}\ADMIN$\LiveKernelReports";
        var result = new List<LiveDump>();
        try
        {
            if (!Directory.Exists(root)) return result;
            var files = new DirectoryInfo(root).EnumerateFiles("*.dmp", new System.IO.EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 3 })
                .OrderByDescending(f => f.LastWriteTime).Take(MaxLiveDumps).ToList();
            foreach (var f in files)
            {
                var component = Path.GetRelativePath(root, f.DirectoryName ?? root);
                if (component == ".") component = "Full";
                try
                {
                    var dump = MinidumpReader.TryRead(f.FullName)
                        // Not a recognised header: still worth listing, from the file name and time.
                        ?? new CrashDumpInfo(f.FullName, f.LastWriteTime, "Live kernel dump", 0, [0, 0, 0, 0], f.Length);
                    result.Add(new LiveDump(dump, component));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    result.Add(new LiveDump(new CrashDumpInfo(f.FullName, f.LastWriteTime, "Live kernel dump (unreadable)", 0, [0, 0, 0, 0], f.Length), component));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Note(notes, $"Live kernel reports {root}: " + (ex is UnauthorizedAccessException ? "access denied (run as administrator)" : ex.Message));
        }
        return result;
    }

    /// <summary>Where AMD and NVIDIA software keep logs and crash dumps (paths vary by driver version).</summary>
    public static IEnumerable<(GpuVendor Vendor, string Folder)> VendorFolders(string? remote, IReadOnlySet<GpuVendor> vendors)
    {
        string Drive(string path) => remote is null ? path : $@"\\{remote}\C$\{path[3..]}";
        var programData = remote is null ? Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) : @"C:\ProgramData";
        var users = remote is null ? Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? @"C:\Users" : @"C:\Users";

        IEnumerable<string> PerUser(string relative)
        {
            string[] profiles;
            try
            {
                profiles = Directory.GetDirectories(Drive(users));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                profiles = [];
            }
            return profiles.Select(p => Path.Combine(p, relative));
        }

        // With no adapters detected (WMI failed), look for both.
        var all = vendors.Count == 0 || !vendors.Overlaps([GpuVendor.Amd, GpuVendor.Nvidia]);
        if (all || vendors.Contains(GpuVendor.Amd))
        {
            yield return (GpuVendor.Amd, Drive(Path.Combine(programData, "AMD")));
            yield return (GpuVendor.Amd, Drive(@"C:\AMD"));
            foreach (var p in PerUser(@"AppData\Local\AMD")) yield return (GpuVendor.Amd, p);
            foreach (var p in PerUser(@"AppData\Local\RadeonInstaller")) yield return (GpuVendor.Amd, p);
        }
        if (all || vendors.Contains(GpuVendor.Nvidia))
        {
            yield return (GpuVendor.Nvidia, Drive(Path.Combine(programData, "NVIDIA")));
            yield return (GpuVendor.Nvidia, Drive(Path.Combine(programData, "NVIDIA Corporation")));
            foreach (var p in PerUser(@"AppData\Local\NVIDIA")) yield return (GpuVendor.Nvidia, p);
            foreach (var p in PerUser(@"AppData\Local\NVIDIA Corporation")) yield return (GpuVendor.Nvidia, p);
        }
    }

    private static (List<VendorLogFile> Files, List<string> Searched) VendorLogs(string? remote, IReadOnlySet<GpuVendor> vendors, DateTime since, List<string> notes, CancellationToken ct)
    {
        var found = new List<VendorLogFile>();
        var searched = new List<string>();
        var options = new System.IO.EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var (vendor, folder) in VendorFolders(remote, vendors))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!Directory.Exists(folder)) continue;
                searched.Add(folder);
                var files = new DirectoryInfo(folder).EnumerateFiles("*", options)
                    .Where(f => !InSkippedDirectory(folder, f.FullName))
                    .Where(f => !SkipFilePrefixes.Any(p => f.Name.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                    .Where(f => f.LastWriteTime >= since)
                    .Where(f => f.Extension.Equals(".log", StringComparison.OrdinalIgnoreCase) || f.Extension.Equals(".txt", StringComparison.OrdinalIgnoreCase)
                                || f.Extension.Equals(".dmp", StringComparison.OrdinalIgnoreCase))
                    .Take(MaxVendorFiles);
                foreach (var f in files)
                {
                    if (f.Extension.Equals(".dmp", StringComparison.OrdinalIgnoreCase))
                    {
                        found.Add(new VendorLogFile(vendor, f.FullName, f.LastWriteTime, f.Length, 0, []));
                        continue;
                    }
                    try
                    {
                        var (count, samples) = VendorLogScanner.Scan(ReadTail(f.FullName), since, fileInWindow: true);
                        if (count > 0) found.Add(new VendorLogFile(vendor, f.FullName, f.LastWriteTime, f.Length, count, samples));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* locked by the driver: skip */ }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                Note(notes, $"Vendor logs {folder}: " + (ex is UnauthorizedAccessException ? "access denied" : ex.Message));
            }
        }
        var ordered = found
            .OrderByDescending(f => f.IsDump).ThenByDescending(f => f.ErrorCount).ThenByDescending(f => f.LastWrite)
            .Take(MaxReportedFiles).ToList();
        return (ordered, searched);
    }

    private static bool InSkippedDirectory(string root, string path)
    {
        var relative = Path.GetRelativePath(root, Path.GetDirectoryName(path) ?? root);
        return relative.Split(Path.DirectorySeparatorChar).Any(part => SkipDirectories.Any(s => part.Equals(s, StringComparison.OrdinalIgnoreCase) || part.EndsWith("Cache", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The last 2 MB of a log, shared-read so a log the driver has open can still be read.</summary>
    private static IEnumerable<string> ReadTail(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > TailBytes) stream.Seek(-TailBytes, SeekOrigin.End);
        using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
        var lines = new List<string>();
        string? line;
        var first = stream.Position > 0;
        while ((line = reader.ReadLine()) is not null)
        {
            if (first) { first = false; continue; } // partial line after the seek
            if (line.IndexOf('\0') >= 0) line = line.Replace("\0", ""); // UTF-16 read as UTF-8
            lines.Add(line);
        }
        return lines;
    }
}
