using System.Management;
using EventTriage.Core.Health;
using EventTriage.Core.Models;
using Microsoft.Win32;

namespace EventTriage.Collection;

/// <summary>
/// Gathers machine health facts via WMI and the registry, locally or on a remote computer.
/// Every check is independent: one that fails (no access, WMI class missing, Remote Registry off)
/// comes back as "Unknown" with the reason, and never stops the others.
/// </summary>
public static class HealthCollector
{
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(30);

    public static Task<IReadOnlyList<HealthCheck>> CollectAsync(string? computerName, TimeSpan? uptime, CancellationToken ct) =>
        Task.Run(() => Collect(computerName, uptime, ct), ct);

    public static IReadOnlyList<HealthCheck> Collect(string? computerName, TimeSpan? uptime, CancellationToken ct = default)
    {
        var remote = CollectionRequest.IsRemoteName(computerName) ? computerName!.Trim() : null;
        var host = remote ?? ".";
        var checks = new List<HealthCheck>();

        // Each check runs in parallel; WMI queries such as Win32_QuickFixEngineering can take several seconds.
        var tasks = new List<Task<IReadOnlyList<HealthCheck>>>
        {
            Run(() => FreeSpace(host)),
            Run(() => [DiskHealth(host)]),
            Run(() => [PendingReboot(remote)]),
            Run(() => [LastUpdate(host)]),
            Run(() => [Antivirus(host)]),
            Run(() => [BitLocker(host)]),
            Run(() => Battery(host) is { } b ? [b] : []),
            Run(() => [Activation(host)]),
            Run(() => [Firewall(host)]),
            Run(() => [DeviceProblems(host)]),
            Run(() => [TpmSecureBoot(host, remote)]),
        };

        Task.WaitAll([.. tasks], ct);
        foreach (var t in tasks) checks.AddRange(t.Result);
        checks.Add(HealthEvaluator.Uptime(uptime));
        return checks;

        static Task<IReadOnlyList<HealthCheck>> Run(Func<IReadOnlyList<HealthCheck>> check) => Task.Run(() =>
        {
            try
            {
                return check();
            }
            catch (Exception ex) // last resort: an unexpected WMI/registry quirk must not sink the scan
            {
                return (IReadOnlyList<HealthCheck>)[HealthCheck.Unknown("Health check", ex.Message)];
            }
        });
    }

    private static IReadOnlyList<HealthCheck> FreeSpace(string host)
    {
        try
        {
            var volumes = Query(host, @"root\cimv2", "SELECT DeviceID, VolumeName, Size, FreeSpace FROM Win32_LogicalDisk WHERE DriveType = 3")
                .Select(o => new VolumeInfo(
                    (string?)o["DeviceID"] ?? "?",
                    ToULong(o["Size"]),
                    ToULong(o["FreeSpace"]),
                    o["VolumeName"] as string))
                .Where(v => v.SizeBytes > 1024UL * 1024 * 1024) // skip tiny recovery/EFI volumes with letters
                .OrderBy(v => v.Drive)
                .ToList();
            return volumes.Count == 0
                ? [HealthCheck.Unknown("Free space", "No fixed drives reported")]
                : volumes.Select(HealthEvaluator.FreeSpace).ToList();
        }
        catch (Exception ex) when (IsWmiFailure(ex))
        {
            return [HealthCheck.Unknown("Free space", Reason(ex))];
        }
    }

    private static HealthCheck DiskHealth(string host)
    {
        const string name = "Disk health (SMART)";
        try
        {
            var predict = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            try
            {
                // Needs admin; the storage namespace below works without it, so this is a bonus signal.
                foreach (var o in Query(host, @"root\wmi", "SELECT InstanceName, PredictFailure FROM MSStorageDriver_FailurePredictStatus"))
                    predict[(string?)o["InstanceName"] ?? ""] = o["PredictFailure"] is true;
            }
            catch (Exception ex) when (IsWmiFailure(ex)) { }

            var anyPredicted = predict.Values.Any(v => v);
            var disks = Query(host, @"root\Microsoft\Windows\Storage", "SELECT FriendlyName, MediaType, HealthStatus, OperationalStatus FROM MSFT_PhysicalDisk")
                .Select(o => new PhysicalDiskInfo(
                    (string?)o["FriendlyName"] ?? "Disk",
                    MediaTypeName(o["MediaType"]),
                    o["HealthStatus"] is null ? null : Convert.ToInt32(o["HealthStatus"]),
                    OperationalStatusName(o["OperationalStatus"]),
                    // SMART instance names don't map cleanly to friendly names; flag all disks only if one predicts failure.
                    predict.Count == 0 ? null : anyPredicted))
                .ToList();
            return HealthEvaluator.DiskHealth(disks);
        }
        catch (Exception ex) when (IsWmiFailure(ex))
        {
            return HealthCheck.Unknown(name, Reason(ex));
        }
    }

    private static HealthCheck PendingReboot(string? remote)
    {
        const string name = "Pending reboot";
        try
        {
            using var hklm = remote is null
                ? RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                : RegistryKey.OpenRemoteBaseKey(RegistryHive.LocalMachine, remote, RegistryView.Registry64);

            bool KeyExists(string path)
            {
                using var k = hklm.OpenSubKey(path);
                return k is not null;
            }

            using var sessionManager = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager");
            var renames = sessionManager?.GetValue("PendingFileRenameOperations") is string[] { Length: > 0 };

            using var active = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ComputerName\ActiveComputerName");
            using var pending = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName");
            var rename = active?.GetValue("ComputerName") is string a && pending?.GetValue("ComputerName") is string p &&
                         !string.Equals(a, p, StringComparison.OrdinalIgnoreCase);

            return HealthEvaluator.PendingReboot(new PendingRebootInfo(
                KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending"),
                KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"),
                renames,
                rename));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return HealthCheck.Unknown(name, remote is null ? ex.Message : $"Remote registry unavailable ({ex.Message.Trim()})");
        }
    }

    private static HealthCheck LastUpdate(string host)
    {
        const string name = "Last Windows update";
        try
        {
            var dates = Query(host, @"root\cimv2", "SELECT HotFixID, InstalledOn FROM Win32_QuickFixEngineering")
                .Select(o => HealthEvaluator.ParseQfeDate(o["InstalledOn"] as string))
                .Where(d => d is not null)
                .ToList();
            return HealthEvaluator.LastUpdate(dates.Count == 0 ? null : dates.Max(), DateTime.Now);
        }
        catch (Exception ex) when (IsWmiFailure(ex))
        {
            return HealthCheck.Unknown(name, Reason(ex));
        }
    }

    private static HealthCheck Antivirus(string host)
    {
        DefenderInfo? defender = null;
        try
        {
            var o = Query(host, @"root\Microsoft\Windows\Defender",
                "SELECT AntivirusEnabled, RealTimeProtectionEnabled, AntivirusSignatureAge, AMRunningMode FROM MSFT_MpComputerStatus").FirstOrDefault();
            if (o is not null)
            {
                defender = new DefenderInfo(
                    o["AntivirusEnabled"] as bool?,
                    o["RealTimeProtectionEnabled"] as bool?,
                    o["AntivirusSignatureAge"] is null ? null : Convert.ToInt32(o["AntivirusSignatureAge"]),
                    o["AMRunningMode"] as string);
            }
        }
        catch (Exception ex) when (IsWmiFailure(ex)) { }

        var products = new List<AntivirusProduct>();
        try
        {
            // Security Center exists on client Windows only; servers simply skip this.
            foreach (var o in Query(host, @"root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct"))
                products.Add(HealthEvaluator.FromSecurityCenter((string?)o["displayName"] ?? "Antivirus", Convert.ToUInt32(o["productState"] ?? 0u)));
        }
        catch (Exception ex) when (IsWmiFailure(ex)) { }

        return HealthEvaluator.Antivirus(defender, products);
    }

    private static HealthCheck BitLocker(string host)
    {
        try
        {
            var volumes = Query(host, @"root\cimv2\Security\MicrosoftVolumeEncryption",
                    "SELECT DriveLetter, ProtectionStatus, ConversionStatus FROM Win32_EncryptableVolume")
                .Where(o => o["DriveLetter"] is string { Length: > 0 })
                .Select(o => new EncryptedVolume((string)o["DriveLetter"], ToInt(o["ProtectionStatus"]), ToInt(o["ConversionStatus"])))
                .OrderBy(v => v.Drive)
                .ToList();
            return MoreHealthChecks.BitLocker(volumes, SystemDrive(host));
        }
        catch (Exception ex) when (IsWmiFailure(ex))
        {
            return HealthCheck.Unknown("BitLocker", Reason(ex) + (ex is ManagementException { ErrorCode: ManagementStatus.AccessDenied } or UnauthorizedAccessException ? " (needs administrator rights)" : ""));
        }
    }

    private static string SystemDrive(string host)
    {
        try
        {
            var o = Query(host, @"root\cimv2", "SELECT SystemDrive FROM Win32_OperatingSystem").FirstOrDefault();
            return o?["SystemDrive"] as string ?? "C:";
        }
        catch (Exception ex) when (IsWmiFailure(ex))
        {
            return "C:";
        }
    }

    private static HealthCheck? Battery(string host)
    {
        try
        {
            if (Query(host, @"root\cimv2", "SELECT Name FROM Win32_Battery").Count == 0) return null;
            var designed = Query(host, @"root\wmi", "SELECT InstanceName, DesignedCapacity FROM BatteryStaticData")
                .ToDictionary(o => (string?)o["InstanceName"] ?? "", o => ToUInt(o["DesignedCapacity"]));
            var full = Query(host, @"root\wmi", "SELECT InstanceName, FullChargedCapacity FROM BatteryFullChargedCapacity")
                .ToDictionary(o => (string?)o["InstanceName"] ?? "", o => ToUInt(o["FullChargedCapacity"]));
            var batteries = designed.Select((d, i) => new BatteryInfo(designed.Count > 1 ? $"Battery {i + 1}" : "Battery",
                d.Value, full.TryGetValue(d.Key, out var f) ? f : 0)).ToList();
            return MoreHealthChecks.Battery(batteries) ?? HealthCheck.Unknown("Battery health", "Capacity not reported");
        }
        catch (Exception ex) when (IsWmiFailure(ex) || ex is ArgumentException)
        {
            return HealthCheck.Unknown("Battery health", Reason(ex));
        }
    }

    private static HealthCheck Activation(string host)
    {
        try
        {
            // 55c92734-... is the Windows application ID; only the installed edition has a partial key.
            var o = Query(host, @"root\cimv2",
                "SELECT LicenseStatus FROM SoftwareLicensingProduct WHERE ApplicationID = '55c92734-d682-4d71-983e-d6ec3f16059f' AND PartialProductKey IS NOT NULL")
                .OrderBy(x => ToInt(x["LicenseStatus"]) == 1 ? 0 : 1)
                .FirstOrDefault();
            return MoreHealthChecks.Activation(o is null ? null : ToInt(o["LicenseStatus"]));
        }
        catch (Exception ex) when (IsWmiFailure(ex))
        {
            return HealthCheck.Unknown("Windows activation", Reason(ex));
        }
    }

    private static HealthCheck Firewall(string host)
    {
        string? other = null;
        try
        {
            foreach (var o in Query(host, @"root\SecurityCenter2", "SELECT displayName, productState FROM FirewallProduct"))
            {
                var p = HealthEvaluator.FromSecurityCenter((string?)o["displayName"] ?? "Firewall", Convert.ToUInt32(o["productState"] ?? 0u));
                if (p.Enabled && !p.Name.Contains("Windows", StringComparison.OrdinalIgnoreCase)) other = p.Name;
            }
        }
        catch (Exception ex) when (IsWmiFailure(ex)) { }

        try
        {
            // Enabled is a GpoBoolean: 1 true, 0 false (2 = not configured, which means on by default).
            var profiles = Query(host, @"root\StandardCimv2", "SELECT Name, Enabled FROM MSFT_NetFirewallProfile")
                .Select(o => ((string?)o["Name"] ?? "Profile", ToInt(o["Enabled"]) != 0))
                .ToList();
            return MoreHealthChecks.Firewall(profiles, other);
        }
        catch (Exception ex) when (IsWmiFailure(ex))
        {
            return other is null ? HealthCheck.Unknown("Firewall", Reason(ex)) : MoreHealthChecks.Firewall([], other);
        }
    }

    private static HealthCheck DeviceProblems(string host)
    {
        try
        {
            var devices = Query(host, @"root\cimv2", "SELECT Name, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0")
                .Select(o => new DeviceProblem((string?)o["Name"] ?? "Unknown device", ToInt(o["ConfigManagerErrorCode"]) ?? 0))
                .ToList();
            return MoreHealthChecks.DeviceProblems(devices);
        }
        catch (Exception ex) when (IsWmiFailure(ex))
        {
            return HealthCheck.Unknown("Device drivers", Reason(ex));
        }
    }

    private static HealthCheck TpmSecureBoot(string host, string? remote)
    {
        bool? present = null, ready = null, secureBoot = null;
        try
        {
            var tpm = Query(host, @"root\cimv2\Security\MicrosoftTpm", "SELECT IsEnabled_InitialValue, IsActivated_InitialValue FROM Win32_Tpm").FirstOrDefault();
            present = tpm is not null;
            if (tpm is not null) ready = tpm["IsEnabled_InitialValue"] is true && tpm["IsActivated_InitialValue"] is true;
        }
        catch (Exception ex) when (IsWmiFailure(ex)) { }

        try
        {
            using var hklm = remote is null
                ? RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                : RegistryKey.OpenRemoteBaseKey(RegistryHive.LocalMachine, remote, RegistryView.Registry64);
            using var state = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
            // No key at all means a legacy BIOS boot, so Secure Boot is off.
            secureBoot = state is null ? false : state.GetValue("UEFISecureBootEnabled") is int v ? v == 1 : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }

        return MoreHealthChecks.TpmSecureBoot(present, ready, secureBoot);
    }

    private static int? ToInt(object? value) => value is null ? null : Convert.ToInt32(value);

    private static uint ToUInt(object? value) => value is null ? 0 : Convert.ToUInt32(value);

    internal static List<ManagementBaseObject> Query(string host, string ns, string wql)
    {
        var scope = new ManagementScope($@"\\{host}\{ns}", new ConnectionOptions { Timeout = QueryTimeout });
        scope.Connect();
        using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(wql),
            new System.Management.EnumerationOptions { Timeout = QueryTimeout, ReturnImmediately = true, Rewindable = false });
        return searcher.Get().Cast<ManagementBaseObject>().ToList();
    }

    internal static bool IsWmiFailure(Exception ex) =>
        ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException
            or TimeoutException or InvalidOperationException or FormatException or InvalidCastException;

    internal static string Reason(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "Access denied",
        ManagementException { ErrorCode: ManagementStatus.InvalidNamespace or ManagementStatus.InvalidClass } => "Not available on this Windows edition",
        ManagementException { ErrorCode: ManagementStatus.AccessDenied } => "Access denied",
        _ => ex.Message.Trim(),
    };

    private static ulong ToULong(object? value) => value is null ? 0 : Convert.ToUInt64(value);

    private static string? MediaTypeName(object? value) => value is null ? null : Convert.ToInt32(value) switch
    {
        3 => "HDD",
        4 => "SSD",
        5 => "SCM",
        _ => null,
    };

    private static string? OperationalStatusName(object? value)
    {
        if (value is not ushort[] codes || codes.Length == 0) return null;
        return string.Join("/", codes.Select(c => c switch
        {
            2 => "OK",
            3 => "Degraded",
            5 => "Predictive Failure",
            6 => "Error",
            10 => "Stopped",
            0xD00B => "Starting",
            0xD012 => "Not ready",
            _ => $"status {c}",
        }));
    }
}
