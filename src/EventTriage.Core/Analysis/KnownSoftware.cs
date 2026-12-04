namespace EventTriage.Core.Analysis;

/// <summary>Names of Windows' own processes and of security products, used to word fixes sensibly.</summary>
public static class KnownSoftware
{
    /// <summary>Windows processes that show up as "slow" when they're really waiting on something else.</summary>
    private static readonly HashSet<string> WindowsProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "svchost.exe", "explorer.exe", "LogonUI.exe", "WmiPrvSE.exe", "WUDFHost.exe", "services.exe", "lsass.exe", "dwm.exe",
        "sihost.exe", "RuntimeBroker.exe", "SearchIndexer.exe", "SearchHost.exe", "csrss.exe", "winlogon.exe", "userinit.exe",
        "ctfmon.exe", "taskhostw.exe", "smss.exe", "wininit.exe", "fontdrvhost.exe", "StartMenuExperienceHost.exe",
        "ShellExperienceHost.exe", "TextInputHost.exe", "dllhost.exe", "conhost.exe", "spoolsv.exe", "audiodg.exe",
        "SecurityHealthService.exe", "SecurityHealthSystray.exe", "WidgetService.exe", "Widgets.exe", "MoUsoCoreWorker.exe",
    };

    /// <summary>Process-name prefixes of antivirus/EDR agents, lower case.</summary>
    private static readonly (string Prefix, string Product)[] SecurityProcesses =
    [
        ("sentinel", "SentinelOne"), ("mssense", "Microsoft Defender for Endpoint"), ("msmpeng", "Microsoft Defender Antivirus"),
        ("mpdefendercoreservice", "Microsoft Defender Antivirus"), ("nissrv", "Microsoft Defender Antivirus"),
        ("csfalcon", "CrowdStrike Falcon"), ("huntress", "Huntress"), ("rio", "Huntress"), ("cyserver", "Cortex XDR"), ("cytray", "Cortex XDR"),
        ("sophos", "Sophos"), ("sedservice", "Sophos"), ("bdservicehost", "Bitdefender"), ("epsecurityservice", "Bitdefender"),
        ("ekrn", "ESET"), ("egui", "ESET"), ("avp", "Kaspersky"), ("mbamservice", "Malwarebytes"), ("mbam", "Malwarebytes"),
        ("ccsvchst", "Symantec"), ("sepwsc", "Symantec"), ("mcshield", "McAfee"), ("mfemms", "Trellix/McAfee"), ("xagt", "Trellix"),
        ("wrsa", "Webroot"), ("avastsvc", "Avast"), ("avgsvc", "AVG"), ("ntrtscan", "Trend Micro"), ("tmbmsrv", "Trend Micro"),
        ("cb.exe", "Carbon Black"), ("repmgr", "Carbon Black"), ("threatlockerservice", "ThreatLocker"), ("blackpoint", "Blackpoint"),
        ("snapagent", "Blackpoint"), ("elastic-agent", "Elastic"), ("cylancesvc", "Cylance"),
    ];

    /// <summary>Words in service display names that belong to antivirus/EDR products.</summary>
    private static readonly (string Contains, string Product)[] SecurityServices =
    [
        ("Defender Advanced Threat Protection", "Microsoft Defender for Endpoint"), ("Microsoft Defender Antivirus", "Microsoft Defender Antivirus"),
        ("Windows Defender Antivirus", "Microsoft Defender Antivirus"), ("Sentinel", "SentinelOne"), ("Huntress", "Huntress"),
        ("CrowdStrike", "CrowdStrike Falcon"), ("Falcon", "CrowdStrike Falcon"), ("Sophos", "Sophos"), ("Bitdefender", "Bitdefender"),
        ("ESET", "ESET"), ("Kaspersky", "Kaspersky"), ("Malwarebytes", "Malwarebytes"), ("Symantec", "Symantec"), ("McAfee", "McAfee"),
        ("Trellix", "Trellix"), ("Webroot", "Webroot"), ("Avast", "Avast"), ("AVG ", "AVG"), ("Trend Micro", "Trend Micro"),
        ("Carbon Black", "Carbon Black"), ("ThreatLocker", "ThreatLocker"), ("Blackpoint", "Blackpoint"), ("Cortex XDR", "Cortex XDR"),
        ("Cylance", "Cylance"), ("Elastic Agent", "Elastic"), ("Datto EDR", "Datto EDR"), ("Datto AV", "Datto AV"),
    ];

    public static bool IsWindowsProcess(string? name) => name is not null && WindowsProcesses.Contains(name.Trim());

    /// <summary>"SentinelOne" for SentinelAgent.exe, or null when it isn't a known security agent.</summary>
    public static string? SecurityProductOfProcess(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var n = name.Trim().ToLowerInvariant();
        foreach (var (prefix, product) in SecurityProcesses)
            if (n.StartsWith(prefix, StringComparison.Ordinal)) return product;
        return null;
    }

    /// <summary>"Microsoft Defender for Endpoint" for "Windows Defender Advanced Threat Protection Service", or null.</summary>
    public static string? SecurityProductOfService(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName)) return null;
        foreach (var (contains, product) in SecurityServices)
            if (displayName.Contains(contains, StringComparison.OrdinalIgnoreCase)) return product;
        return null;
    }
}
