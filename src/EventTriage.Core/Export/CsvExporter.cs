using System.Text;
using EventTriage.Core.Analysis;
using EventTriage.Core.Models;

namespace EventTriage.Core.Export;

/// <summary>Full results as CSV (RFC 4180 quoting), one row per event.</summary>
public static class CsvExporter
{
    public static readonly string[] Header =
    [
        "Computer", "Log", "Source", "EventId", "Level", "TimeCreated", "Category", "RuleSeverity", "Issue", "Details", "Explanation", "Fix", "Ignored", "Message",
    ];

    public static string Build(TriageResult result)
    {
        var sb = new StringBuilder();
        AppendRow(sb, Header);
        // Known-harmless events are included (marked in the Ignored column) so the CSV is the complete record.
        foreach (var e in result.Events.Concat(result.IgnoredEvents).OrderByDescending(e => e.TimeCreated))
        {
            AppendRow(sb,
            [
                string.IsNullOrEmpty(e.MachineName) ? result.Machine.ComputerName : e.MachineName,
                e.LogName,
                e.DisplaySource,
                e.EventId.ToString(),
                e.Level.ToDisplay(),
                Format.Timestamp(e.TimeCreated),
                e.Flag?.Category ?? "",
                e.Flag?.Severity.ToString() ?? "",
                e.Flag?.Title ?? "",
                e.Flag?.Details ?? "",
                e.Flag?.Explanation ?? "",
                e.Flag?.Rule.Fix ?? "",
                e.Ignored?.Reason ?? "",
                e.Message,
            ]);
        }
        return sb.ToString();
    }

    public static void Write(TriageResult result, string path) =>
        // BOM so Excel opens non-ASCII text correctly.
        File.WriteAllText(path, Build(result), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

    public static string Escape(string? value)
    {
        value ??= "";
        // Neutralise spreadsheet formula injection from event text.
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' && !double.TryParse(value, out _))
            value = "'" + value;
        var needsQuotes = value.IndexOfAny([',', '"', '\r', '\n']) >= 0;
        return needsQuotes ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }

    private static void AppendRow(StringBuilder sb, IEnumerable<string> fields)
    {
        sb.Append(string.Join(",", fields.Select(Escape)));
        sb.Append("\r\n");
    }
}
