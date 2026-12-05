namespace EventTriage.App.ViewModels;

/// <summary>Segoe Fluent Icons / Segoe MDL2 Assets glyphs for problem areas, so a card reads at a glance.</summary>
public static class Glyphs
{
    public const string Ok = "";        // CheckMark
    public const string Warning = "";   // Warning
    public const string Error = "";     // ErrorBadge
    public const string Power = "";     // PowerButton
    public const string Disk = "";      // HardDrive
    public const string Hardware = "";  // DeveloperTools (chip)
    public const string Lock = "";      // Lock
    public const string Service = "";   // Settings
    public const string App = "";       // AllApps
    public const string Network = "";   // Wifi
    public const string People = "";    // People (Group Policy)
    public const string Update = "";    // Sync
    public const string Display = "";   // TVMonitor
    public const string Certificate = "";
    public const string Clock = "";     // Recent
    public const string Stopwatch = "";
    public const string Shield = "";
    public const string Battery = "\uE83F"; // Battery10
    public const string Info = "";

    public static string ForCategory(string category) => category switch
    {
        "Disk / storage" => Disk,
        "BSOD / unexpected shutdown" => Power,
        "Hardware errors" => Hardware,
        "Failed logons / lockouts" => Lock,
        "Service failures" => Service,
        "App crashes / hangs" => App,
        "Network / DNS" => Network,
        "Group Policy" => People,
        "Windows Update" => Update,
        "Display / drivers" => Display,
        "Certificates / TLS" => Certificate,
        "Time sync" => Clock,
        "Slow boot / logon" => Stopwatch,
        _ => Info,
    };

    /// <summary>Picks an icon from a finding's title ("Blue screen ...", "Slow startup ...", "... keeps crashing").</summary>
    public static string ForFinding(string title)
    {
        bool Has(string s) => title.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (Has("keeps crashing alongside") || Has("Defender") || Has("Sentinel") || Has("antivirus")) return Shield;
        if (Has("slow")) return Stopwatch;
        if (Has("graphics") || Has("GPU") || Has("display")) return Display;
        if (Has("blue screen") || Has("power loss") || Has("hard reset") || Has("restart")) return Power;
        if (Has("disk") || Has("drive") || Has("storage")) return Disk;
        if (Has("hardware") || Has("memory") || Has("WHEA") || Has("CPU")) return Hardware;
        if (Has("network") || Has("Wi-Fi") || Has("DNS") || Has("domain")) return Network;
        if (Has("logon") || Has("lockout")) return Lock;
        if (Has("driver")) return Display;
        if (Has("crash") || Has("hang")) return App;
        return Warning;
    }

    public static string ForHealth(string name)
    {
        bool Has(string s) => name.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (Has("space") || Has("disk")) return Disk;
        if (Has("BitLocker") || Has("TPM") || Has("Firewall")) return Lock;
        if (Has("battery")) return Battery;
        if (Has("activation")) return Certificate;
        if (Has("Device drivers")) return Hardware;
        if (Has("reboot") || Has("uptime")) return Power;
        if (Has("update")) return Update;
        if (Has("antivirus")) return Shield;
        if (Has("blue screen") || Has("crash")) return Error;
        if (Has("stability")) return Hardware;
        if (Has("graphics") || Has("GPU") || Has("driver")) return Display;
        return Info;
    }
}
