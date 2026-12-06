using EventTriage.Core.Health;
using EventTriage.Core.Models;

namespace EventTriage.Core.Gpu;

public static class GpuEvaluator
{
    /// <summary>Drivers older than this get an amber "consider updating".</summary>
    public static readonly TimeSpan OldDriver = TimeSpan.FromDays(365);

    public static IReadOnlyList<HealthCheck> Checks(GpuInsight gpu, DateTime now)
    {
        var list = new List<HealthCheck>();
        if (!gpu.AdaptersChecked)
            list.Add(HealthCheck.Unknown("GPU driver", gpu.Notes.FirstOrDefault(n => n.StartsWith("Display adapters", StringComparison.Ordinal)) ?? "Display adapters could not be read."));
        else
            foreach (var a in gpu.Adapters.Where(a => a.Vendor != GpuVendor.Microsoft || gpu.Adapters.Count == 1))
                list.Add(Driver(a, now));
        list.Add(LiveDumps(gpu));
        return list;
    }

    public static HealthCheck Driver(GpuAdapter a, DateTime now)
    {
        var name = "GPU driver";
        if (a.ProblemCode is int code and not 0)
            return new HealthCheck(name, StatusColor.Red, $"{a.Name}: device problem (code {code})",
                code == 43 ? "Windows stopped the device because it reported problems (code 43): driver crash, power or a failing card." : $"Device Manager reports problem code {code}.",
                "Clean-install the graphics driver; if it persists, reseat the card and its power cables and test in another slot or PC.");
        if (a.Vendor == GpuVendor.Microsoft)
            return new HealthCheck(name, StatusColor.Amber, a.Name, "Windows is using the basic display driver, so the real graphics driver isn't installed or failed to load.",
                "Install the graphics driver from AMD, NVIDIA or Intel (or the PC maker).");
        // Only vendor drivers age: Windows' inbox and virtual-machine display drivers carry a fixed 2006 date.
        if (a.Vendor is GpuVendor.Amd or GpuVendor.Nvidia or GpuVendor.Intel && a.DriverDate is DateTime d && now - d > OldDriver)
            return new HealthCheck(name, StatusColor.Amber, a.Text, $"Driver is {(int)((now - d).TotalDays / 30)} months old.",
                a.Vendor switch
                {
                    GpuVendor.Amd => "Update with AMD Software: Adrenalin Edition (recommended driver), or from amd.com/support.",
                    GpuVendor.Nvidia => "Update with the NVIDIA app or from nvidia.com/drivers.",
                    GpuVendor.Intel => "Update with Intel Driver & Support Assistant or the PC maker's driver.",
                    _ => "Update the graphics driver.",
                });
        return new HealthCheck(name, StatusColor.Green, a.Text);
    }

    /// <summary>The name of the live dump health check, so findings can say they cover it.</summary>
    public const string LiveDumpsName = "GPU hangs (live dumps)";

    public static HealthCheck LiveDumps(GpuInsight gpu)
    {
        const string name = LiveDumpsName;
        var graphics = gpu.GraphicsLiveDumps.OrderByDescending(d => d.Dump.Time).ToList();
        if (graphics.Count == 0)
            return new HealthCheck(name, StatusColor.Green, "None in window",
                gpu.OlderLiveDumpCount > 0 ? $"{gpu.OlderLiveDumpCount} older live dump(s) in LiveKernelReports." : null);
        var last = graphics[0];
        return new HealthCheck(name, graphics.Count >= 5 ? StatusColor.Red : StatusColor.Amber,
            $"{graphics.Count} in window, last {last.Dump.Time:yyyy-MM-dd HH:mm} ({last.Dump.Stop.Name})",
            last.Dump.Stop.Meaning,
            last.Dump.Stop.Fix);
    }
}
