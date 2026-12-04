using EventTriage.Core.Models;

namespace EventTriage.Core.Cli;

public enum OutputFormat { Text, Json, Csv, Html }

/// <summary>Parsed command line for EventTriageCli.exe. Kept in Core so parsing is unit-tested.</summary>
public sealed record CliOptions
{
    public string? ComputerName { get; init; }
    public TimeWindow Window { get; init; } = TimeWindow.OneDay;
    public OutputFormat Format { get; init; } = OutputFormat.Text;
    public string? OutputPath { get; init; }
    public string? RulesPath { get; init; }
    public bool IncludeAllEvents { get; init; }
    public bool ExitZero { get; init; }
    public bool Quiet { get; init; }
    public bool ShowHelp { get; init; }
    public bool SkipHealth { get; init; }
    public string? BaselinePath { get; init; }
    public string? SaveBaselinePath { get; init; }

    public const string Usage = """
        EventTriageCli - Windows event log triage for scripts and RMM tools

        Usage: EventTriageCli.exe [options]

          -c, --computer NAME     Scan a remote computer (default: this computer)
          -w, --window WINDOW     1h, 24h (default), 7d or 30d
          -f, --format FORMAT     text (ticket summary, default), json, csv or html
          -o, --output PATH       Write to a file instead of standard output
          -r, --rules PATH        rules.json to use (default: next to the exe, else built-in rules)
              --all-events        JSON: include every event, not just flagged ones
              --baseline PATH     Compare with a saved baseline: what happened since, what's new, what's gone
              --save-baseline PATH  Save this scan as a baseline (e.g. right after a fix)
              --no-health         Skip the disk/update/antivirus health checks (faster)
              --exit-zero         Always exit 0 when the scan succeeds
          -q, --quiet             No progress messages on standard error
          -h, --help              Show this help

        Exit codes: 0 green, 1 amber, 2 red, 3 scan failed (e.g. remote unreachable), 4 bad arguments.
        """;

    /// <summary>Parses arguments. Returns null and sets <paramref name="error"/> if they are invalid.</summary>
    public static CliOptions? Parse(IReadOnlyList<string> args, out string? error)
    {
        error = null;
        var o = new CliOptions();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            string? Value()
            {
                if (i + 1 < args.Count && !args[i + 1].StartsWith('-')) return args[++i];
                return null;
            }

            switch (arg.ToLowerInvariant())
            {
                case "-h" or "--help" or "/?" or "-?":
                    o = o with { ShowHelp = true };
                    break;
                case "-c" or "--computer":
                    var computer = Value();
                    if (computer is null) { error = $"{arg} needs a computer name."; return null; }
                    o = o with { ComputerName = computer };
                    break;
                case "-w" or "--window":
                    var w = WindowFromCode(Value());
                    if (w is null) { error = $"{arg} must be 1h, 24h, 7d or 30d."; return null; }
                    o = o with { Window = w };
                    break;
                case "-f" or "--format":
                    var f = Value()?.ToLowerInvariant();
                    OutputFormat? format = f switch
                    {
                        "text" or "txt" => OutputFormat.Text,
                        "json" => OutputFormat.Json,
                        "csv" => OutputFormat.Csv,
                        "html" => OutputFormat.Html,
                        _ => null,
                    };
                    if (format is null) { error = $"{arg} must be text, json, csv or html."; return null; }
                    o = o with { Format = format.Value };
                    break;
                case "-o" or "--output":
                    var path = Value();
                    if (path is null) { error = $"{arg} needs a file path."; return null; }
                    o = o with { OutputPath = path };
                    break;
                case "-r" or "--rules":
                    var rules = Value();
                    if (rules is null) { error = $"{arg} needs a file path."; return null; }
                    o = o with { RulesPath = rules };
                    break;
                case "--all-events":
                    o = o with { IncludeAllEvents = true };
                    break;
                case "--baseline":
                    var b = Value();
                    if (b is null) { error = $"{arg} needs a file path."; return null; }
                    o = o with { BaselinePath = b };
                    break;
                case "--save-baseline":
                    var sb = Value();
                    if (sb is null) { error = $"{arg} needs a file path."; return null; }
                    o = o with { SaveBaselinePath = sb };
                    break;
                case "--no-health":
                    o = o with { SkipHealth = true };
                    break;
                case "--exit-zero":
                    o = o with { ExitZero = true };
                    break;
                case "-q" or "--quiet":
                    o = o with { Quiet = true };
                    break;
                default:
                    error = $"Unknown option '{arg}'. Use --help for usage.";
                    return null;
            }
        }
        return o;
    }

    public static TimeWindow? WindowFromCode(string? code) => code?.ToLowerInvariant() switch
    {
        "1h" => TimeWindow.OneHour,
        "24h" or "1d" => TimeWindow.OneDay,
        "7d" => TimeWindow.SevenDays,
        "30d" => TimeWindow.ThirtyDays,
        _ => null,
    };

    public static class ExitCodes
    {
        public const int Green = 0;
        public const int Amber = 1;
        public const int Red = 2;
        public const int ScanFailed = 3;
        public const int BadArguments = 4;

        public static int For(StatusColor status, bool exitZero) =>
            exitZero ? Green : status switch
            {
                StatusColor.Red => Red,
                StatusColor.Amber => Amber,
                _ => Green,
            };
    }
}
