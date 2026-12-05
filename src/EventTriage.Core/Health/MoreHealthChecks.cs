using EventTriage.Core.Models;

namespace EventTriage.Core.Health;

/// <summary>One volume from Win32_EncryptableVolume: ProtectionStatus 0 off, 1 on, 2 unknown (locked).</summary>
public sealed record EncryptedVolume(string Drive, int? ProtectionStatus, int? ConversionStatus);

/// <summary>A battery's designed and current full-charge capacity (mWh), from root\WMI.</summary>
public sealed record BatteryInfo(string Name, uint DesignedCapacity, uint FullChargedCapacity);

/// <summary>A device Device Manager shows with a problem (Win32_PnPEntity.ConfigManagerErrorCode).</summary>
public sealed record DeviceProblem(string Name, int Code);

/// <summary>
/// The second set of health checks: BitLocker, battery wear, Windows activation, firewall, devices with driver
/// problems, and TPM / Secure Boot. Pure, so the thresholds are unit-tested.
/// </summary>
public static class MoreHealthChecks
{
    public const int BatteryAmberPercent = 80, BatteryRedPercent = 60;

    /// <summary>Amber when the Windows drive isn't protected. Other drives are listed in the detail.</summary>
    public static HealthCheck BitLocker(IReadOnlyList<EncryptedVolume> volumes, string systemDrive = "C:")
    {
        const string name = "BitLocker";
        if (volumes.Count == 0) return HealthCheck.Unknown(name, "No volumes reported");
        var sys = volumes.FirstOrDefault(v => v.Drive.Equals(systemDrive, StringComparison.OrdinalIgnoreCase)) ?? volumes[0];
        string Describe(EncryptedVolume v) => $"{v.Drive} " + (v.ProtectionStatus switch
        {
            1 => "protected",
            0 when v.ConversionStatus is 1 => "encrypted, protection suspended",
            0 when v.ConversionStatus is 2 => "encrypting",
            0 => "not protected",
            2 => "locked",
            _ => "unknown",
        });
        var detail = string.Join("; ", volumes.Select(Describe));
        if (sys.ProtectionStatus == 1)
            return new HealthCheck(name, StatusColor.Green, $"{sys.Drive} protected", detail);
        if (sys.ProtectionStatus == 0 && sys.ConversionStatus == 1)
            return new HealthCheck(name, StatusColor.Amber, $"{sys.Drive} suspended", detail,
                "Resume BitLocker protection (manage-bde -protectors -enable C:). It's often left suspended after a BIOS or firmware update.");
        if (sys.ProtectionStatus == 0)
            return new HealthCheck(name, StatusColor.Amber, $"{sys.Drive} not encrypted", detail,
                "If this PC holds client data, turn on BitLocker (or the device encryption your policy uses) and store the recovery key in AD, Entra ID or your RMM.");
        return HealthCheck.Unknown(name, detail);
    }

    /// <summary>Null when the PC has no battery (desktops and servers get no tile at all).</summary>
    public static HealthCheck? Battery(IReadOnlyList<BatteryInfo> batteries)
    {
        const string name = "Battery health";
        var usable = batteries.Where(b => b.DesignedCapacity > 0 && b.FullChargedCapacity > 0).ToList();
        if (usable.Count == 0) return batteries.Count == 0 ? null : HealthCheck.Unknown(name, "Capacity not reported");
        var worst = usable.MinBy(b => (double)b.FullChargedCapacity / b.DesignedCapacity)!;
        var pct = (int)Math.Round(100.0 * Math.Min(worst.FullChargedCapacity, worst.DesignedCapacity) / worst.DesignedCapacity);
        var status = pct < BatteryRedPercent ? StatusColor.Red : pct < BatteryAmberPercent ? StatusColor.Amber : StatusColor.Green;
        return new HealthCheck(name, status, $"{pct}% of original capacity",
            $"{worst.Name}: holds {worst.FullChargedCapacity / 1000.0:0.#} Wh of {worst.DesignedCapacity / 1000.0:0.#} Wh designed.",
            status == StatusColor.Green ? null
                : "The battery is worn: expect short runtime and sudden shutdowns at a few percent. Run 'powercfg /batteryreport' for the history and plan a replacement.");
    }

    /// <summary>SoftwareLicensingProduct.LicenseStatus for Windows: 1 licensed, 0 unlicensed, 2-6 grace or notification.</summary>
    public static HealthCheck Activation(int? licenseStatus)
    {
        const string name = "Windows activation";
        return licenseStatus switch
        {
            null => HealthCheck.Unknown(name, "Licence status not reported"),
            1 => new HealthCheck(name, StatusColor.Green, "Activated"),
            0 => new HealthCheck(name, StatusColor.Red, "Not activated", null, ActivationFix),
            2 or 3 or 4 or 6 => new HealthCheck(name, StatusColor.Amber, "Grace period", "Windows is running on a temporary grace period.", ActivationFix),
            5 => new HealthCheck(name, StatusColor.Red, "Not genuine / notification mode", null, ActivationFix),
            _ => HealthCheck.Unknown(name, $"Licence status {licenseStatus}"),
        };
    }

    private const string ActivationFix = "Open Settings > System > Activation, check the product key or digital licence, and that the PC can reach Microsoft's activation servers (or your KMS host).";

    /// <summary>Amber if any Windows Firewall profile is off and no other firewall is registered.</summary>
    public static HealthCheck Firewall(IReadOnlyList<(string Profile, bool Enabled)> profiles, string? otherFirewall)
    {
        const string name = "Firewall";
        if (!string.IsNullOrWhiteSpace(otherFirewall))
            return new HealthCheck(name, StatusColor.Green, $"{otherFirewall} on");
        if (profiles.Count == 0) return HealthCheck.Unknown(name, "Firewall profiles not reported");
        var off = profiles.Where(p => !p.Enabled).Select(p => p.Profile).ToList();
        if (off.Count == 0) return new HealthCheck(name, StatusColor.Green, "On (all profiles)");
        return new HealthCheck(name, off.Count == profiles.Count ? StatusColor.Red : StatusColor.Amber,
            off.Count == profiles.Count ? "Off" : $"Off for {string.Join(", ", off)}",
            string.Join("; ", profiles.Select(p => $"{p.Profile} {(p.Enabled ? "on" : "off")}")),
            "Turn Windows Firewall back on for every profile (Windows Security > Firewall & network protection), or check the replacement firewall is running.");
    }

    /// <summary>Amber when Device Manager shows problem devices. Disabled devices (code 22) are left out.</summary>
    public static HealthCheck DeviceProblems(IReadOnlyList<DeviceProblem> devices)
    {
        const string name = "Device drivers";
        var bad = devices.Where(d => d.Code is not (0 or 22)).ToList();
        if (bad.Count == 0) return new HealthCheck(name, StatusColor.Green, "No problem devices");
        var names = bad.Take(4).Select(d => $"{d.Name} (code {d.Code}: {CodeMeaning(d.Code)})");
        return new HealthCheck(name, StatusColor.Amber, bad.Count == 1 ? "1 device with a problem" : $"{bad.Count} devices with problems",
            string.Join("; ", names) + (bad.Count > 4 ? $"; and {bad.Count - 4} more" : ""),
            "Open Device Manager, install or roll back the driver for each device with a yellow mark, or remove it and scan for hardware changes.");
    }

    public static string CodeMeaning(int code) => code switch
    {
        1 => "not configured",
        3 => "driver corrupted or out of memory",
        10 => "device cannot start",
        12 => "not enough free resources",
        14 => "restart needed",
        18 => "reinstall the drivers",
        19 => "registry problem",
        21 => "being removed",
        24 => "not present or not working",
        28 => "no driver installed",
        31 => "driver failed to load",
        32 => "driver service disabled",
        37 => "driver failed to initialise",
        39 => "driver missing or corrupted",
        43 => "Windows stopped it after it reported problems",
        45 => "not connected",
        52 => "driver signature can't be verified",
        _ => "see Device Manager",
    };

    /// <summary>Green when a TPM is ready and Secure Boot is on; amber otherwise. Unknown parts don't count against it.</summary>
    public static HealthCheck TpmSecureBoot(bool? tpmPresent, bool? tpmReady, bool? secureBoot)
    {
        const string name = "TPM / Secure Boot";
        if (tpmPresent is null && secureBoot is null) return HealthCheck.Unknown(name, "Couldn't read TPM or Secure Boot state (needs administrator rights)");
        var tpm = tpmPresent switch
        {
            false => "no TPM",
            true when tpmReady == false => "TPM not ready",
            true => "TPM ready",
            null => "TPM unknown",
        };
        var sb = secureBoot switch { true => "Secure Boot on", false => "Secure Boot off", null => "Secure Boot unknown" };
        var problem = tpmPresent == false || (tpmPresent == true && tpmReady == false) || secureBoot == false;
        return new HealthCheck(name, problem ? StatusColor.Amber : StatusColor.Green, $"{tpm}, {sb}", null,
            problem ? "Turn on the TPM (fTPM / PTT) and Secure Boot in the firmware setup. Windows 11, BitLocker and Windows Hello need them." : null);
    }
}
