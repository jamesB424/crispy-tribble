using EventTriage.Core.Models;

namespace EventTriage.App.Services;

/// <summary>
/// Command line: EventTriage.exe [--computer NAME] [--window 1h|24h|boot|7d|30d] [FILE.evtx...] [--no-scan]
/// Also used to carry state across "Restart as administrator".
/// </summary>
public sealed record StartupOptions(string? ComputerName, TimeWindow Window, bool AutoScan)
{
    /// <summary>.evtx files passed on the command line (or by double-clicking one with "Open with EventTriage").</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>True when --window was given, so it wins over the window remembered from last time.</summary>
    public bool WindowGiven { get; init; }

    public static StartupOptions Parse(IReadOnlyList<string> args)
    {
        string? computer = null;
        var window = TimeWindow.OneDay;
        var autoScan = true;
        var windowGiven = false;
        var files = new List<string>();

        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i].ToLowerInvariant();
            string? Next() => i + 1 < args.Count ? args[++i] : null;
            switch (a)
            {
                case "--computer" or "-c":
                    computer = Next();
                    break;
                case "--window" or "-w":
                    var w = WindowFromCode(Next());
                    windowGiven |= w is not null;
                    window = w ?? window;
                    break;
                case "--no-scan":
                    autoScan = false;
                    break;
                default:
                    if (args[i].EndsWith(".evtx", StringComparison.OrdinalIgnoreCase)) files.Add(args[i]);
                    break;
            }
        }
        return new StartupOptions(computer, window, autoScan) { Files = files, WindowGiven = windowGiven };
    }

    public static TimeWindow? WindowFromCode(string? code) => code?.ToLowerInvariant() switch
    {
        "1h" => TimeWindow.OneHour,
        "24h" or "1d" => TimeWindow.OneDay,
        "7d" => TimeWindow.SevenDays,
        "30d" => TimeWindow.ThirtyDays,
        "boot" => TimeWindow.SinceBoot,
        _ => null,
    };

    public static string CodeFor(TimeWindow w) =>
        w.IsSinceBoot ? "boot" : w == TimeWindow.OneHour ? "1h" : w == TimeWindow.SevenDays ? "7d" : w == TimeWindow.ThirtyDays ? "30d" : "24h";

    public static IEnumerable<string> ToArgs(string? computer, TimeWindow window)
    {
        if (!string.IsNullOrWhiteSpace(computer)) { yield return "--computer"; yield return computer.Trim(); }
        yield return "--window";
        yield return CodeFor(window);
    }
}
