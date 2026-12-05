using EventTriage.Core.Export;
using EventTriage.Core.Models;

namespace EventTriage.Core.Health;

/// <summary>Turns raw machine facts into red/amber/green checks. Pure, so the thresholds are unit-tested.</summary>
public static class HealthEvaluator
{
    public const double FreeRedPercent = 5, FreeAmberPercent = 15;
    public const double FreeRedGb = 5, FreeAmberGb = 15;
    public const int UpdateAmberDays = 35, UpdateRedDays = 60;
    public const int UptimeAmberDays = 30, UptimeRedDays = 90;
    public const int SignatureAmberDays = 3, SignatureRedDays = 7;

    /// <summary>Red under 5% or 5 GB free, amber under 15% or 15 GB.</summary>
    public static HealthCheck FreeSpace(VolumeInfo v)
    {
        var name = $"Free space {v.Drive}";
        if (v.SizeBytes == 0) return HealthCheck.Unknown(name, "Size not reported");

        var freeGb = v.FreeBytes / 1024d / 1024 / 1024;
        var sizeGb = v.SizeBytes / 1024d / 1024 / 1024;
        var pct = 100d * v.FreeBytes / v.SizeBytes;
        var status = pct < FreeRedPercent || freeGb < FreeRedGb ? StatusColor.Red
            : pct < FreeAmberPercent || freeGb < FreeAmberGb ? StatusColor.Amber
            : StatusColor.Green;
        return new HealthCheck(name, status, $"{pct:0}% free ({freeGb:0.#} GB of {sizeGb:0} GB)",
            Fix: status == StatusColor.Green ? null
                : "Run Disk Cleanup (cleanmgr /sageset) including Windows Update files, empty the recycle bin, and check large folders with a tool like WizTree.");
    }

    /// <summary>MSFT_PhysicalDisk HealthStatus (0 Healthy, 1 Warning, 2 Unhealthy) plus SMART predict-failure.</summary>
    public static HealthCheck DiskHealth(IReadOnlyList<PhysicalDiskInfo> disks)
    {
        const string name = "Disk health (SMART)";
        if (disks.Count == 0) return HealthCheck.Unknown(name, "No physical disks reported");

        var bad = disks.Where(d => d.PredictFailure == true || d.HealthStatus == 2).ToList();
        var warn = disks.Where(d => d.PredictFailure != true && d.HealthStatus == 1).ToList();
        string Describe(PhysicalDiskInfo d) =>
            $"{d.Name}{(string.IsNullOrWhiteSpace(d.MediaType) ? "" : $" ({d.MediaType})")}: " +
            (d.PredictFailure == true ? "SMART predicts failure" : HealthText(d.HealthStatus)) +
            (string.IsNullOrWhiteSpace(d.OperationalStatus) || d.OperationalStatus == "OK" ? "" : $", {d.OperationalStatus}");

        var detail = string.Join("; ", disks.Select(Describe));
        const string fix = "Back up now, check the drive with CrystalDiskInfo or 'Get-PhysicalDisk | Get-StorageReliabilityCounter', and plan a replacement.";
        if (bad.Count > 0) return new HealthCheck(name, StatusColor.Red, $"{bad.Count} disk(s) failing", detail, fix);
        if (warn.Count > 0) return new HealthCheck(name, StatusColor.Amber, $"{warn.Count} disk(s) with warnings", detail, fix);
        if (disks.All(d => d.HealthStatus is null or 5 && d.PredictFailure is null))
            return new HealthCheck(name, null, "Unknown", detail);
        return new HealthCheck(name, StatusColor.Green, disks.Count == 1 ? "Healthy" : $"{disks.Count} disks healthy", detail);
    }

    private static string HealthText(int? status) => status switch
    {
        0 => "Healthy",
        1 => "Warning",
        2 => "Unhealthy",
        _ => "Unknown",
    };

    /// <summary>CBS or Windows Update reboot flags are amber; pending file renames alone are common and harmless.</summary>
    public static HealthCheck PendingReboot(PendingRebootInfo p)
    {
        const string name = "Pending reboot";
        var reasons = new List<string>();
        if (p.ComponentServicing) reasons.Add("Windows servicing");
        if (p.WindowsUpdate) reasons.Add("Windows Update");
        if (p.ComputerRename) reasons.Add("computer rename");
        if (reasons.Count > 0)
            return new HealthCheck(name, StatusColor.Amber, "Yes: " + string.Join(", ", reasons),
                p.FileRenames ? "Also has pending file rename operations." : null,
                "Reboot to finish installing updates; some fixes and updates won't take effect until then.");
        return new HealthCheck(name, StatusColor.Green, "No",
            p.FileRenames ? "Only pending file renames (left by installers; usually harmless)." : null);
    }

    public static HealthCheck LastUpdate(DateTime? lastInstalled, DateTime now)
    {
        const string name = "Last Windows update";
        if (lastInstalled is not DateTime when) return HealthCheck.Unknown(name, "No installed updates reported");
        var days = (int)Math.Floor((now - when).TotalDays);
        var status = days > UpdateRedDays ? StatusColor.Red : days > UpdateAmberDays ? StatusColor.Amber : StatusColor.Green;
        return new HealthCheck(name, status, $"{when:yyyy-MM-dd} ({Math.Max(days, 0)} days ago)",
            Fix: status == StatusColor.Green ? null
                : "Check Windows Update (Settings > Windows Update), look for WindowsUpdateClient 20 failures above, and make sure updates aren't paused or blocked by policy.");
    }

    public static HealthCheck Uptime(TimeSpan? uptime)
    {
        const string name = "Uptime";
        if (uptime is not TimeSpan u) return HealthCheck.Unknown(name, "Unknown");
        var status = u.TotalDays > UptimeRedDays ? StatusColor.Red : u.TotalDays > UptimeAmberDays ? StatusColor.Amber : StatusColor.Green;
        return new HealthCheck(name, status, Format.Duration(u),
            Fix: status == StatusColor.Green ? null : "Reboot soon: long uptimes leave updates half-installed and memory leaks unchecked.");
    }

    /// <summary>
    /// Green if Defender real-time protection is on with fresh signatures, or another enabled antivirus is registered.
    /// </summary>
    public static HealthCheck Antivirus(DefenderInfo? defender, IReadOnlyList<AntivirusProduct> thirdParty)
    {
        const string name = "Antivirus";
        var other = thirdParty.FirstOrDefault(p => p.Enabled && !IsDefender(p.Name));
        var defenderOn = defender is { AntivirusEnabled: true, RealTimeProtectionEnabled: true };

        if (defenderOn)
        {
            var age = defender!.SignatureAgeDays;
            var status = age > SignatureRedDays ? StatusColor.Red : age > SignatureAmberDays ? StatusColor.Amber : StatusColor.Green;
            return new HealthCheck(name, status,
                "Microsoft Defender on" + (age is int a ? $", signatures {a} day(s) old" : ""),
                other is null ? null : $"Also registered: {other.Name}",
                status == StatusColor.Green ? null : "Update signatures (Update-MpSignature) and check the PC can reach Windows Update.");
        }

        if (other is not null)
        {
            return new HealthCheck(name, other.UpToDate ? StatusColor.Green : StatusColor.Amber,
                $"{other.Name} on" + (other.UpToDate ? "" : ", definitions out of date"),
                defender is null ? null : $"Defender: {DescribeDefender(defender)}",
                other.UpToDate ? null : $"Update {other.Name}'s definitions and check its console.");
        }

        if (defender is null && thirdParty.Count == 0)
            return HealthCheck.Unknown(name, "Couldn't read Defender or Security Center status");

        // Say exactly what's off, so the headline and the detail line agree.
        if (defender is { AntivirusEnabled: true, RealTimeProtectionEnabled: not true })
            return new HealthCheck(name, StatusColor.Red, "Real-time protection is off",
                "Microsoft Defender is installed, but real-time protection is turned off and no other antivirus is active." +
                (string.IsNullOrWhiteSpace(defender.RunningMode) ? "" : $" Defender mode: {defender.RunningMode}."),
                "Turn real-time protection back on in Windows Security (Virus & threat protection > Manage settings), " +
                "and check no policy or tool has switched it off.");

        return new HealthCheck(name, StatusColor.Red, "No antivirus running",
            defender is null ? "No antivirus product reported as enabled." : $"Microsoft Defender is {DescribeDefenderPlain(defender)}, and no other antivirus is active.",
            "Turn Microsoft Defender back on in Windows Security, or check the installed antivirus is running and licensed.");
    }

    private static string DescribeDefenderPlain(DefenderInfo d) =>
        d.AntivirusEnabled == false ? "turned off" : d.RunningMode is { Length: > 0 } m ? $"in {m} mode" : "not running";

    // Careful: "Bitdefender" also contains "defender".
    private static bool IsDefender(string name) =>
        name.Contains("Windows Defender", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Microsoft Defender", StringComparison.OrdinalIgnoreCase);

    private static string DescribeDefender(DefenderInfo d) =>
        (d.AntivirusEnabled == true ? "enabled" : "antivirus off") +
        (d.RealTimeProtectionEnabled == true ? ", real-time on" : ", real-time off") +
        (string.IsNullOrWhiteSpace(d.RunningMode) ? "" : $", mode {d.RunningMode}");

    /// <summary>
    /// Win32_QuickFixEngineering.InstalledOn comes as "M/d/yyyy" on most systems, occasionally as a hex FILETIME.
    /// </summary>
    public static DateTime? ParseQfeDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim();
        string[] formats = ["M/d/yyyy", "MM/dd/yyyy", "yyyyMMdd", "d/M/yyyy", "yyyy-MM-dd"];
        if (DateTime.TryParseExact(v, formats, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeLocal, out var d))
            return d;
        if (long.TryParse(v, System.Globalization.NumberStyles.HexNumber, null, out var fileTime) && fileTime > 0)
        {
            try { return DateTime.FromFileTime(fileTime); }
            catch (ArgumentOutOfRangeException) { }
        }
        return null;
    }

    /// <summary>Worst known status across checks, or null if none are known.</summary>
    public static StatusColor? Worst(IEnumerable<HealthCheck> checks)
    {
        StatusColor? worst = null;
        foreach (var c in checks)
            if (c.Status is StatusColor s && (worst is null || s > worst)) worst = s;
        return worst;
    }

    /// <summary>Decodes Security Center's AntiVirusProduct.productState (enabled and definitions up to date).</summary>
    public static AntivirusProduct FromSecurityCenter(string name, uint productState) =>
        new(name, Enabled: ((productState >> 12) & 0xF) is 1 or 3, UpToDate: ((productState >> 4) & 0xF) == 0);
}
