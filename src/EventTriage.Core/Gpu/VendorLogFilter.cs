namespace EventTriage.Core.Gpu;

/// <summary>
/// Which files under the AMD/NVIDIA folders are worth scanning for driver errors. Caches aren't logs, and
/// installer logs (AMD chipset software, setupapi copies, MSI logs) record installs, not graphics driver trouble.
/// </summary>
public static class VendorLogFilter
{
    /// <summary>
    /// Log files that aren't the driver: NVIDIA's nvtopps (performance tuning / optimal settings service) logs
    /// "ERROR!" for laptops and cards it can't tune, which says nothing about driver health. setupapi.dev.log is
    /// Windows' device install log, which AMD's chipset installer copies next to its own.
    /// </summary>
    public static readonly string[] SkipFilePrefixes = ["nvtopps", "setupapi"];

    /// <summary>Folders under these names are caches or installers, not driver logs.</summary>
    public static readonly string[] SkipDirectories =
    [
        "DXCache", "GLCache", "NV_Cache", "ShaderCache", "DxcCache", "VkCache", "Cache", "CefCache", "GPUCache", "Code Cache",
        "Downloader", "Installer2", "Packages",
        // C:\AMD\Chipset_Software holds the chipset installer's logs (MSI SECREPAIR lines, file copy errors):
        // nothing to do with the graphics card.
        "Chipset_Software", "Chipset",
    ];

    /// <summary>True when <paramref name="path"/> (a file under <paramref name="root"/>) shouldn't be scanned.</summary>
    public static bool IsSkipped(string root, string path)
    {
        var name = FileName(path);
        if (SkipFilePrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase))) return true;
        var rootParts = Split(root).Length;
        var parts = Split(path);
        var folders = parts.Skip(rootParts).Take(Math.Max(0, parts.Length - rootParts - 1));
        return folders.Any(part => SkipDirectories.Any(s => part.Equals(s, StringComparison.OrdinalIgnoreCase))
                                   || part.EndsWith("Cache", StringComparison.OrdinalIgnoreCase)
                                   || part.StartsWith("Chipset", StringComparison.OrdinalIgnoreCase));
    }

    private static string[] Split(string path) => path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);

    private static string FileName(string path)
    {
        var parts = Split(path);
        return parts.Length == 0 ? "" : parts[^1];
    }
}
