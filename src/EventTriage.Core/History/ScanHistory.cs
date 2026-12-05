using System.Text.Json;
using System.Text.Json.Serialization;
using EventTriage.Core.Analysis;
using EventTriage.Core.Health;
using EventTriage.Core.Models;

namespace EventTriage.Core.History;

/// <summary>One line of a PC's scan history: just the counts, never event text.</summary>
public sealed record HistoryEntry(
    DateTime At,
    string Window,
    StatusColor Status,
    int Problems,
    int Errors,
    int HealthWarnings)
{
    /// <summary>Higher is worse. Status dominates; problem cards then errors break ties.</summary>
    [JsonIgnore]
    public double Score => (int)Status * 1000 + Problems * 10 + Math.Min(Errors, 500) / 50.0 + HealthWarnings * 5;

    public static HistoryEntry From(TriageResult r) => new(
        r.CollectedAt,
        r.Window.Label,
        r.OverallStatus,
        r.Findings.Count + r.Groups.Count(g => g.IsFlagged),
        r.Events.Count(e => e.Level is EventLevelKind.Critical or EventLevelKind.Error),
        r.Health.Count(h => h.Status is StatusColor.Amber or StatusColor.Red));
}

public enum Trend { None, Better, Same, Worse }

/// <summary>
/// A small per-computer scan log (%LOCALAPPDATA%\EventTriage\history\COMPUTER.jsonl), so the Overview can show
/// whether a PC is getting better or worse across visits. Only counts and the status colour are kept.
/// </summary>
public static class ScanHistory
{
    public const int MaxEntries = 50;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string PathFor(string settingsDirectory, string computer)
    {
        var name = new string(computer.Trim().ToUpperInvariant()
            .Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_').ToArray());
        return Path.Combine(settingsDirectory, "history", name + ".jsonl");
    }

    public static IReadOnlyList<HistoryEntry> Load(string path)
    {
        if (!File.Exists(path)) return [];
        var list = new List<HistoryEntry>();
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                if (JsonSerializer.Deserialize<HistoryEntry>(line, Json) is { } e) list.Add(e);
            }
            catch (JsonException) { } // a damaged line shouldn't lose the rest
        }
        return list.OrderBy(e => e.At).ToList();
    }

    /// <summary>Appends the entry and trims the file to the newest <see cref="MaxEntries"/>. Returns the full history.</summary>
    public static IReadOnlyList<HistoryEntry> Append(string path, HistoryEntry entry)
    {
        var list = Load(path).Append(entry).OrderBy(e => e.At).TakeLast(MaxEntries).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, list.Select(e => JsonSerializer.Serialize(e, Json)));
        return list;
    }

    /// <summary>Latest scan against the average of up to three before it.</summary>
    public static Trend TrendOf(IReadOnlyList<HistoryEntry> history)
    {
        if (history.Count < 2) return Trend.None;
        var latest = history[^1];
        var before = history.Take(history.Count - 1).TakeLast(3).Average(e => e.Score);
        var diff = latest.Score - before;
        var margin = Math.Max(5, before * 0.15);
        return diff > margin ? Trend.Worse : diff < -margin ? Trend.Better : Trend.Same;
    }

    public static string Describe(IReadOnlyList<HistoryEntry> history) => TrendOf(history) switch
    {
        Trend.Worse => $"Worse than the last {Math.Min(3, history.Count - 1)} scan{(history.Count > 2 ? "s" : "")}",
        Trend.Better => $"Better than the last {Math.Min(3, history.Count - 1)} scan{(history.Count > 2 ? "s" : "")}",
        Trend.Same => "About the same as recent scans",
        _ => "First scan of this PC",
    };
}
