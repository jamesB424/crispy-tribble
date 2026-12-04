using EventTriage.Core.Models;

namespace EventTriage.Core.Health;

/// <summary>
/// One machine health fact shown next to the event results (free space, SMART, pending reboot...).
/// <see cref="Status"/> is null when the check couldn't run (e.g. no access); that never affects the overall colour.
/// </summary>
public sealed record HealthCheck(string Name, StatusColor? Status, string Value, string? Detail = null, string? Fix = null)
{
    public string StatusWord => Status switch
    {
        StatusColor.Red => "Red",
        StatusColor.Amber => "Amber",
        StatusColor.Green => "Green",
        _ => "Unknown",
    };

    /// <summary>"Free space C: 2% free", "Pending reboot: No" (no doubled colon after a drive letter).</summary>
    public string Text => (Name.EndsWith(':') ? Name + " " : Name + ": ") + Value;

    public static HealthCheck Unknown(string name, string why) => new(name, null, "Unknown", why);
}

/// <summary>Raw facts gathered on Windows; <see cref="HealthEvaluator"/> turns them into checks.</summary>
public sealed record VolumeInfo(string Drive, ulong SizeBytes, ulong FreeBytes, string? Label = null);

public sealed record PhysicalDiskInfo(string Name, string? MediaType, int? HealthStatus, string? OperationalStatus, bool? PredictFailure);

public sealed record PendingRebootInfo(bool ComponentServicing, bool WindowsUpdate, bool FileRenames, bool ComputerRename);

public sealed record DefenderInfo(bool? AntivirusEnabled, bool? RealTimeProtectionEnabled, int? SignatureAgeDays, string? RunningMode);

public sealed record AntivirusProduct(string Name, bool Enabled, bool UpToDate);
