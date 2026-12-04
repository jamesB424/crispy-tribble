namespace EventTriage.Core.Crashes;

/// <summary>What the header of a Windows crash dump (C:\Windows\Minidump\*.dmp or MEMORY.DMP) says.</summary>
public sealed record CrashDumpInfo(
    string Path,
    DateTime Time,
    string Kind,
    uint BugcheckCode,
    IReadOnlyList<ulong> Parameters,
    long SizeBytes)
{
    public StopCode Stop => StopCodes.Lookup(BugcheckCode);

    /// <summary>"0x0000009F DRIVER_POWER_STATE_FAILURE"</summary>
    public string StopText => $"0x{BugcheckCode:X8} {Stop.Name}";

    public string ParameterText => string.Join(", ", Parameters.Select(p => $"0x{p:X}"));

    public string FileName => Path[(Path.LastIndexOfAny(['\\', '/']) + 1)..];
}

/// <summary>A software install/update/removal from Reliability Monitor: "what changed before it broke".</summary>
public sealed record ReliabilityChange(DateTime Time, string Product, string Source, string Message)
{
    /// <summary>Microsoft Store app updates ("9WZDNCRFJ3PT-MICROSOFT.ZUNEMUSIC"): frequent and rarely relevant.</summary>
    public bool IsStoreApp => System.Text.RegularExpressions.Regex.IsMatch(Product, "^[0-9A-Z]{12}-");

    public string Text => $"{Format(Time)} {Product}" + (string.IsNullOrWhiteSpace(Message) ? "" : $": {Message}");

    private static string Format(DateTime t) => t.ToString("yyyy-MM-dd HH:mm");
}

/// <summary>Crash dumps, Reliability Monitor's stability index and recent software changes for one scan.</summary>
public sealed class CrashInsight
{
    public IReadOnlyList<CrashDumpInfo> Dumps { get; init; } = [];

    /// <summary>Dumps found but outside the time window (shown as history, don't affect the colour).</summary>
    public int OlderDumpCount { get; init; }

    /// <summary>Reliability Monitor's System Stability Index, 1 (bad) to 10 (good). Null if unavailable.</summary>
    public double? StabilityIndex { get; init; }

    public IReadOnlyList<ReliabilityChange> Changes { get; init; } = [];

    /// <summary>Changes worth showing: everything except Microsoft Store app updates.</summary>
    public IReadOnlyList<ReliabilityChange> NotableChanges => Changes.Where(c => !c.IsStoreApp).ToList();

    public int StoreAppChangeCount => Changes.Count(c => c.IsStoreApp);

    /// <summary>Why a source could not be read ("Minidump folder: access denied (run as administrator)").</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>True if the dump folder could be read at all (so "no dumps" means none, not "couldn't look").</summary>
    public bool DumpsChecked { get; init; }

    public bool StabilityChecked { get; init; }
}
