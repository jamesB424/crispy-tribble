using EventTriage.Core.Models;

namespace EventTriage.App.Services;

/// <summary>
/// Command line: EventTriage.exe [--computer NAME] [--window 1h|24h|7d|30d] [--no-scan]
/// Also used to carry state across "Restart as administrator".
/// </summary>
public sealed record StartupOptions(string? ComputerName, TimeWindow Window, bool AutoScan)
{
    public static StartupOptions Parse(IReadOnlyList<string> args)
    {
        string? computer = null;
        var window = TimeWindow.OneDay;
        var autoScan = true;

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
                    window = WindowFromCode(Next()) ?? window;
                    break;
                case "--no-scan":
                    autoScan = false;
                    break;
            }
        }
        return new StartupOptions(computer, window, autoScan);
    }

    public static TimeWindow? WindowFromCode(string? code) => code?.ToLowerInvariant() switch
    {
        "1h" => TimeWindow.OneHour,
        "24h" or "1d" => TimeWindow.OneDay,
        "7d" => TimeWindow.SevenDays,
        "30d" => TimeWindow.ThirtyDays,
        _ => null,
    };

    public static string CodeFor(TimeWindow w) =>
        w == TimeWindow.OneHour ? "1h" : w == TimeWindow.SevenDays ? "7d" : w == TimeWindow.ThirtyDays ? "30d" : "24h";

    public static IEnumerable<string> ToArgs(string? computer, TimeWindow window)
    {
        if (!string.IsNullOrWhiteSpace(computer)) { yield return "--computer"; yield return computer.Trim(); }
        yield return "--window";
        yield return CodeFor(window);
    }
}
