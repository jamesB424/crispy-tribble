using EventTriage.Core.Crashes;

namespace EventTriage.Core.Gpu;

public enum GpuVendor { Other, Amd, Nvidia, Intel, Microsoft }

/// <summary>A display adapter as Win32_VideoController reports it.</summary>
public sealed record GpuAdapter(
    string Name,
    string? DriverVersion,
    DateTime? DriverDate,
    int? ProblemCode,
    string? PnpDeviceId)
{
    public GpuVendor Vendor => GpuVendors.FromName(Name, PnpDeviceId);

    /// <summary>"AMD Radeon RX 7800 XT, driver 32.0.21025.1024 (2025-09-15)"</summary>
    public string Text =>
        Name + (DriverVersion is null ? "" : $", driver {DriverVersion}") + (DriverDate is DateTime d ? $" ({d:yyyy-MM-dd})" : "");
}

public static class GpuVendors
{
    public static GpuVendor FromName(string? name, string? pnpId = null)
    {
        var n = (name ?? "") + " " + (pnpId ?? "");
        if (n.Contains("VEN_1002", StringComparison.OrdinalIgnoreCase) || Has(n, "AMD") || Has(n, "Radeon") || Has(n, "ATI ")) return GpuVendor.Amd;
        if (n.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase) || Has(n, "NVIDIA") || Has(n, "GeForce") || Has(n, "Quadro")) return GpuVendor.Nvidia;
        if (n.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase) || Has(n, "Intel")) return GpuVendor.Intel;
        if (Has(n, "Microsoft Basic Display") || Has(n, "Microsoft Remote Display")) return GpuVendor.Microsoft;
        return GpuVendor.Other;

        static bool Has(string s, string word) => s.Contains(word, StringComparison.OrdinalIgnoreCase);
    }

    public static string Name(GpuVendor v) => v switch
    {
        GpuVendor.Amd => "AMD",
        GpuVendor.Nvidia => "NVIDIA",
        GpuVendor.Intel => "Intel",
        GpuVendor.Microsoft => "Microsoft",
        _ => "GPU",
    };

    /// <summary>Words that mark a software change or event text as being about graphics drivers.</summary>
    public static bool MentionsGraphics(string? text) =>
        !string.IsNullOrEmpty(text) &&
        new[] { "AMD Software", "Adrenalin", "Radeon", "AMD Display", "NVIDIA", "GeForce", "Intel(R) Graphics", "Intel(R) Arc",
                "Intel(R) UHD", "Intel(R) Iris", "Display adapter", "Display driver", "Graphics driver" }
            .Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
}

/// <summary>A live kernel dump in C:\Windows\LiveKernelReports (Windows recovered without a blue screen).</summary>
public sealed record LiveDump(CrashDumpInfo Dump, string Component)
{
    public bool IsGraphics => StopCodes.IsGraphics(Dump.BugcheckCode) || Component.Equals("WATCHDOG", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A line from an AMD/NVIDIA log file that looks like an error.</summary>
public sealed record VendorLogLine(DateTime? Time, string Text);

/// <summary>An AMD or NVIDIA log or dump file changed during the time window.</summary>
public sealed record VendorLogFile(GpuVendor Vendor, string Path, DateTime LastWrite, long Size, int ErrorCount, IReadOnlyList<VendorLogLine> Samples)
{
    public bool IsDump => Path.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase);
    public string FileName => Path[(Path.LastIndexOfAny(['\\', '/']) + 1)..];
}

public sealed class GpuInsight
{
    public IReadOnlyList<GpuAdapter> Adapters { get; init; } = [];
    public bool AdaptersChecked { get; init; }

    /// <summary>Live dumps in the time window (all components).</summary>
    public IReadOnlyList<LiveDump> LiveDumps { get; init; } = [];
    public int OlderLiveDumpCount { get; init; }

    /// <summary>Vendor log and dump files written in the window, most errors first.</summary>
    public IReadOnlyList<VendorLogFile> VendorLogs { get; init; } = [];

    /// <summary>Folders that were searched for vendor logs (for "nothing found" messages).</summary>
    public IReadOnlyList<string> SearchedFolders { get; init; } = [];

    public IReadOnlyList<string> Notes { get; init; } = [];

    public IEnumerable<LiveDump> GraphicsLiveDumps => LiveDumps.Where(d => d.IsGraphics);

    public GpuVendor PrimaryVendor =>
        Adapters.Select(a => a.Vendor).FirstOrDefault(v => v is GpuVendor.Amd or GpuVendor.Nvidia,
            Adapters.Select(a => a.Vendor).FirstOrDefault(v => v != GpuVendor.Microsoft, GpuVendor.Other));
}
