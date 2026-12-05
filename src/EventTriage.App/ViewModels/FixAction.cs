namespace EventTriage.App.ViewModels;

/// <summary>
/// A button on a problem card that opens the right Windows tool, or (for a few safe, well-known fixes) makes the
/// change after asking. Tools open on the PC running EventTriage; for a remote PC only tools that can point at
/// another computer are offered.
/// </summary>
public sealed record FixAction(string Label, string File, string? Arguments = null, bool Elevate = false, string? Confirm = null)
{
    /// <summary>The actions for one card. <paramref name="remote"/> is the scanned computer's name when it isn't this one.</summary>
    public static IReadOnlyList<FixAction> For(ProblemCardViewModel card, string? remote, bool fromFile)
    {
        if (fromFile) return [];
        return remote is null ? Local(card) : Remote(remote);
    }

    private static IReadOnlyList<FixAction> Remote(string computer) =>
    [
        new("Computer Management", "compmgmt.msc", $"/computer:\\\\{computer}"),
        new("Event Viewer", "eventvwr.exe", computer),
    ];

    private static readonly FixAction EventViewer = new("Event Viewer", "eventvwr.msc");
    private static readonly FixAction Reliability = new("Reliability Monitor", "perfmon.exe", "/rel");
    private static readonly FixAction DeviceManager = new("Device Manager", "devmgmt.msc");
    private static readonly FixAction WindowsUpdate = new("Windows Update", "ms-settings:windowsupdate");
    private static readonly FixAction WindowsSecurity = new("Windows Security", "windowsdefender://threat");
    private static readonly FixAction DiskManagement = new("Disk Management", "diskmgmt.msc");

    /// <summary>Turns Defender real-time protection back on. Tamper Protection or a policy can still refuse it.</summary>
    public static readonly FixAction DefenderOn = new("Turn protection on", "powershell.exe",
        "-NoProfile -WindowStyle Hidden -Command \"Set-MpPreference -DisableRealtimeMonitoring $false\"", Elevate: true,
        Confirm: "Turn Microsoft Defender real-time protection back on? Windows will ask for administrator rights. " +
                 "If Tamper Protection or a policy turned it off, change it there instead.");

    private static IReadOnlyList<FixAction> Local(ProblemCardViewModel card)
    {
        var title = card.Title;
        bool Has(string s) => title.Contains(s, StringComparison.OrdinalIgnoreCase);

        if (card.Kind == "Health")
        {
            if (title.StartsWith("Free space", StringComparison.OrdinalIgnoreCase))
            {
                var drive = title.Length >= 13 && title[12] == ':' ? title.Substring(11, 2) : "C:";
                return [new("Disk Cleanup", "cleanmgr.exe", $"/d {drive[0]}"), new("Storage settings", "ms-settings:storagesense")];
            }
            if (Has("Disk health")) return [DiskManagement, EventViewer];
            if (Has("Pending reboot") || Has("Uptime") || Has("Last Windows update")) return [WindowsUpdate];
            if (Has("Antivirus"))
                return Has("Real-time protection is off") ? [DefenderOn, WindowsSecurity] : [WindowsSecurity];
            if (Has("BitLocker")) return [new("BitLocker settings", "control.exe", "/name Microsoft.BitLockerDriveEncryption")];
            if (Has("Battery")) return [new("Power settings", "ms-settings:powersleep")];
            if (Has("Windows activation")) return [new("Activation settings", "ms-settings:activation")];
            if (Has("Firewall")) return [new("Firewall settings", "windowsdefender://network"), new("Advanced firewall", "wf.msc")];
            if (Has("Device drivers")) return [DeviceManager];
            if (Has("TPM")) return [new("TPM management", "tpm.msc"), new("Device security", "windowsdefender://devicesecurity")];
            if (Has("Blue screen") || Has("Stability")) return [Reliability];
            if (Has("GPU") || Has("graphics")) return [DeviceManager];
            return [EventViewer];
        }

        return Glyphs.ForFinding(title) switch
        {
            Glyphs.Shield => [WindowsSecurity, Reliability],
            Glyphs.Stopwatch => [new("Startup apps", "ms-settings:startupapps"), new("Task Manager", "taskmgr.exe")],
            Glyphs.Display => [DeviceManager, Reliability],
            Glyphs.Power => [Reliability, EventViewer],
            Glyphs.Disk => [DiskManagement, EventViewer],
            Glyphs.Hardware when Has("memory") => [new("Memory Diagnostic", "mdsched.exe"), Reliability],
            Glyphs.Hardware => [Reliability, DeviceManager],
            Glyphs.Network => [new("Network settings", "ms-settings:network-status"), EventViewer],
            Glyphs.Lock => [new("Local users", "lusrmgr.msc"), EventViewer],
            Glyphs.App => [Reliability, new("Installed apps", "ms-settings:appsfeatures")],
            _ => [EventViewer],
        };
    }
}
