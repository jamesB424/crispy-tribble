using System.Globalization;
using System.Text.RegularExpressions;

namespace EventTriage.Core.Gpu;

/// <summary>
/// Pulls error-looking lines out of AMD/NVIDIA log files. The formats aren't documented and vary by
/// version, so this is a keyword scan with a best-effort timestamp at the start of each line.
/// </summary>
public static partial class VendorLogScanner
{
    public const int MaxSamples = 8;

    [GeneratedRegex(@"\b(error|errors|fail|failed|failure|fatal|timeout|timed out|tdr|crash|crashed|exception|hang|hung|not responding|stopped responding|bugcheck|livekernel)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ErrorWords();

    /// <summary>Lines that mention errors in passing but aren't errors.</summary>
    [GeneratedRegex(@"\b(no error|0 error|errors?\s*[:=]\s*0\b|without error|success|succeeded|error ?code\s*[:=]\s*0x0+\b|ErrorReporting|TdrDelay|TdrLevel)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NotErrors();

    /// <summary>
    /// A timestamp near the start of the line, after an optional prefix such as "#3(W)[" (NVIDIA containers).
    /// Also NVIDIA's "[07:46:18.905 2026/12/03]" (time first) form.
    /// </summary>
    [GeneratedRegex(@"^.{0,12}?(?<![\d:])(\d{4}[-/.]\d{1,2}[-/.]\d{1,2}[ T_]\d{1,2}:\d{2}(:\d{2})?|\d{1,2}[-/.]\d{1,2}[-/.]\d{4}[ T_,]+\d{1,2}:\d{2}(:\d{2})?( ?[AP]M)?|(?<time>\d{1,2}:\d{2}:\d{2})(\.\d+)? (?<date>\d{4}/\d{1,2}/\d{1,2}))")]
    private static partial Regex LeadingTimestamp();

    /// <summary>
    /// A debug, info, trace or warning level marker at the start of the line: NVIDIA's "#7(D)" and "#3(W)",
    /// or "[INFO]", "WARN:" and similar. Those lines aren't errors even when they say "failed" or "timeout".
    /// </summary>
    [GeneratedRegex(@"^.{0,40}?(\((D|I|W|V|T)\)|\[(DEBUG|DBG|INFO|INF|TRACE|TRC|VERBOSE|WARN|WARNING|WRN)\]|\b(DEBUG|INFO|TRACE|VERBOSE|WARN|WARNING)\b\s*[:|\]])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NonErrorLevel();

    private static readonly string[] Formats =
    [
        "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-ddTHH:mm:ss", "yyyy/MM/dd HH:mm:ss", "yyyy.MM.dd HH:mm:ss", "yyyy-MM-dd_HH:mm:ss",
        "MM/dd/yyyy HH:mm:ss", "M/d/yyyy H:mm:ss", "M/d/yyyy h:mm:ss tt", "MM/dd/yyyy hh:mm:ss tt", "dd.MM.yyyy HH:mm:ss", "M/d/yyyy, h:mm:ss tt",
        "MM-dd-yyyy HH:mm:ss",
    ];

    public static DateTime? ParseTimestamp(string line)
    {
        var m = LeadingTimestamp().Match(line);
        if (!m.Success) return null;
        var text = m.Groups["time"].Success ? $"{m.Groups["date"].Value} {m.Groups["time"].Value}" : m.Groups[1].Value.Replace('_', ' ');
        return DateTime.TryParseExact(text, Formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var t) ? t : null;
    }

    public static bool LooksLikeError(string line) => ErrorWords().IsMatch(line) && !NotErrors().IsMatch(line) && !NonErrorLevel().IsMatch(line);

    /// <summary>
    /// Error lines on or after <paramref name="since"/>. Lines without a timestamp count only if the file
    /// itself was written in the window (<paramref name="fileInWindow"/>), since we can't place them in time.
    /// </summary>
    public static (int Count, List<VendorLogLine> Samples) Scan(IEnumerable<string> lines, DateTime since, bool fileInWindow)
    {
        var count = 0;
        var samples = new List<VendorLogLine>();
        DateTime? current = null;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var t = ParseTimestamp(line);
            if (t is not null) current = t; // continuation lines inherit the last timestamp
            if (!LooksLikeError(line)) continue;
            var when = t ?? current;
            if (when is DateTime w ? w < since : !fileInWindow) continue;
            count++;
            samples.Add(new VendorLogLine(when, line.Length <= 220 ? line : line[..217] + "..."));
            if (samples.Count > MaxSamples) samples.RemoveAt(0); // keep the most recent
        }
        return (count, samples);
    }
}
