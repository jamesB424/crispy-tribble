using EventTriage.Core.Models;

namespace EventTriage.Core.Cli;

public enum OutputFormat { Text, Json, Csv, Html, Markdown, Short }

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

    /// <summary>--brand-name / --brand-logo: your company name and logo on HTML reports.</summary>
    public string? BrandName { get; init; }
    public string? BrandLogo { get; init; }

    /// <summary>--from/--to: a custom date range (whole days). Turned into <see cref="Window"/> by <see cref="ResolveWindow"/>.</summary>
    public DateTime? From { get; init; }
    public DateTime? To { get; init; }

    /// <summary>--file: saved .evtx files to read instead of a live computer.</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>The window to scan, with --from/--to applied.</summary>
    public TimeWindow ResolveWindow(DateTime now) =>
        From is null && To is null ? Window : TimeWindow.Between(From ?? To!.Value, To ?? now, now);

    /// <summary>Multi-PC scan: names from --computers and --computers-file (the file is read by the CLI).</summary>
    public IReadOnlyList<string> Computers { get; init; } = [];
    public string? ComputersFile { get; init; }
    public string? AdGroup { get; init; }
    public int Parallel { get; init; } = 4;

    /// <summary>Multi-PC scan: also save each computer's own HTML report into this folder.</summary>
    public string? ReportsDir { get; init; }

    public bool IsFleet => Computers.Count > 0 || ComputersFile is not null || AdGroup is not null;

    public const string Usage = """
        EventTriageCli - Windows event log triage for scripts and RMM tools

        Usage: EventTriageCli.exe [options]

          -c, --computer NAME     Scan a remote computer (default: this computer)
          -w, --window WINDOW     1h, 24h (default), boot (since last boot), 7d or 30d
              --from DATE         Start of a custom date range, e.g. 2026-11-28
              --to DATE           End of a custom date range (default: today)
              --file PATH         Read a saved .evtx file instead of a live computer (repeat for more files)
          -f, --format FORMAT     text (ticket summary, default), md (Markdown ticket), short (a few lines),
                                  json, csv or html
          -o, --output PATH       Write to a file instead of standard output
          -r, --rules PATH        rules.json to use (default: next to the exe, else built-in rules)
              --all-events        JSON: include every event, not just flagged ones
              --baseline PATH     Compare with a saved baseline: what happened since, what's new, what's gone
              --save-baseline PATH  Save this scan as a baseline (e.g. right after a fix)
              --brand-name NAME   Your company name on HTML reports
              --brand-logo PATH   Your logo (png, jpg, gif, bmp or svg, up to 1 MB) on HTML reports
              --no-health         Skip the disk/update/antivirus health checks (faster)
              --exit-zero         Always exit 0 when the scan succeeds

        Several computers (one red/amber/green table, worst first):
              --computers A,B,C   Scan these computers
              --computers-file F  Scan the computers listed in a text file (one per line, # for comments)
              --ad-group NAME     Scan the computers in an AD group (nested groups included)
              --parallel N        How many to scan at once (default 4)
              --reports-dir DIR   Also save each computer's full HTML report in DIR (linked from the HTML table)
          The table uses --format (text, csv, html or json) and --output like a single scan.
          -q, --quiet             No progress messages on standard error
          -h, --help              Show this help

        Exit codes: 0 green, 1 amber, 2 red, 3 scan failed (e.g. remote unreachable), 4 bad arguments.
        For several computers the exit code is the worst one; a computer that can't be scanned counts as amber.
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
                    if (w is null) { error = $"{arg} must be 1h, 24h, boot, 7d or 30d."; return null; }
                    o = o with { Window = w };
                    break;
                case "--from" or "--to":
                    var raw = Value();
                    if (!TryParseDate(raw, out var date)) { error = $"{arg} needs a date like 2026-11-28."; return null; }
                    o = arg.Equals("--from", StringComparison.OrdinalIgnoreCase) ? o with { From = date } : o with { To = date };
                    break;
                case "--file":
                    var evtx = Value();
                    if (evtx is null) { error = $"{arg} needs the path of a saved .evtx file."; return null; }
                    o = o with { Files = [.. o.Files, evtx] };
                    break;
                case "-f" or "--format":
                    var f = Value()?.ToLowerInvariant();
                    OutputFormat? format = f switch
                    {
                        "text" or "txt" => OutputFormat.Text,
                        "json" => OutputFormat.Json,
                        "csv" => OutputFormat.Csv,
                        "html" => OutputFormat.Html,
                        "md" or "markdown" => OutputFormat.Markdown,
                        "short" => OutputFormat.Short,
                        _ => null,
                    };
                    if (format is null) { error = $"{arg} must be text, md, short, json, csv or html."; return null; }
                    o = o with { Format = format.Value };
                    break;
                case "--brand-name":
                    var brand = Value();
                    if (string.IsNullOrWhiteSpace(brand)) { error = $"{arg} needs your company name."; return null; }
                    o = o with { BrandName = brand };
                    break;
                case "--brand-logo":
                    var logo = Value();
                    if (logo is null) { error = $"{arg} needs the path of an image file."; return null; }
                    o = o with { BrandLogo = logo };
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
                case "--computers":
                    var list = Value();
                    if (list is null) { error = $"{arg} needs computer names, e.g. PC01,PC02."; return null; }
                    o = o with { Computers = [.. o.Computers, .. EventTriage.Core.Analysis.FleetReport.ParseComputerList(list)] };
                    break;
                case "--computers-file":
                    var file = Value();
                    if (file is null) { error = $"{arg} needs a file path."; return null; }
                    o = o with { ComputersFile = file };
                    break;
                case "--ad-group":
                    var group = Value();
                    if (group is null) { error = $"{arg} needs a group name."; return null; }
                    o = o with { AdGroup = group };
                    break;
                case "--parallel":
                    if (!int.TryParse(Value(), out var n) || n < 1 || n > 32) { error = $"{arg} must be a number from 1 to 32."; return null; }
                    o = o with { Parallel = n };
                    break;
                case "--reports-dir":
                    var dir = Value();
                    if (dir is null) { error = $"{arg} needs a folder path."; return null; }
                    o = o with { ReportsDir = dir };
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
        if (o.Files.Count > 0 && (o.IsFleet || o.ComputerName is not null)) { error = "--file reads a saved log; don't combine it with --computer or --computers."; return null; }
        if (o.IsFleet && o.ComputerName is not null) { error = "Use either --computer or --computers/--computers-file/--ad-group, not both."; return null; }
        if (o.IsFleet && (o.BaselinePath is not null || o.SaveBaselinePath is not null)) { error = "Baselines work on one computer at a time."; return null; }
        return o;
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

    /// <summary>yyyy-MM-dd (or anything the current culture reads as a date).</summary>
    public static bool TryParseDate(string? value, out DateTime date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        return DateTime.TryParseExact(value.Trim(), ["yyyy-MM-dd", "yyyy-MM-ddTHH:mm"], System.Globalization.CultureInfo.InvariantCulture,
                   System.Globalization.DateTimeStyles.AssumeLocal, out date) ||
               DateTime.TryParse(value.Trim(), out date);
    }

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
