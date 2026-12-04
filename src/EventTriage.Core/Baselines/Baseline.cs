using System.Text.Json;
using System.Text.Json.Serialization;
using EventTriage.Core.Analysis;
using EventTriage.Core.Models;

namespace EventTriage.Core.Baselines;

/// <summary>
/// A saved snapshot of what a scan found, used to answer "what's happened since?" after a fix.
/// Stores issue/event signatures with counts and last-seen times, not the events themselves.
/// </summary>
public sealed class Baseline
{
    public int SchemaVersion { get; set; } = 1;
    public string Computer { get; set; } = "";
    public DateTime SavedAt { get; set; }
    public string Window { get; set; } = "";

    /// <summary>Signature → what it was, how often, and when last seen.</summary>
    public Dictionary<string, BaselineEntry> Entries { get; set; } = [];

    /// <summary>Health check name → status word at the time.</summary>
    public Dictionary<string, string> Health { get; set; } = [];

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>
    /// Flagged events are keyed by issue and details ("Failed logon|CONTOSO\bob ..."), so a new account or service
    /// shows up as new; unflagged events by provider and event ID.
    /// </summary>
    public static string SignatureOf(TriageEvent e) =>
        e.Flag is { } f
            ? $"issue|{f.Title}|{f.Details ?? ""}"
            : $"event|{e.ProviderName}|{e.EventId}";

    public static string LabelOf(TriageEvent e) =>
        e.Flag is { } f
            ? f.Title + (string.IsNullOrWhiteSpace(f.Details) ? "" : $" ({f.Details})")
            : $"{e.DisplaySource} {e.EventId}";

    public static Baseline From(TriageResult result)
    {
        var b = new Baseline
        {
            Computer = result.Machine.ComputerName,
            SavedAt = result.CollectedAt,
            Window = result.Window.Label,
        };
        foreach (var g in result.Events.GroupBy(SignatureOf))
        {
            b.Entries[g.Key] = new BaselineEntry
            {
                Label = LabelOf(g.First()),
                Count = g.Count(),
                LastSeen = g.Max(e => e.TimeCreated),
                Flagged = g.First().Flag is not null,
            };
        }
        foreach (var h in result.Health)
            b.Health[h.Name] = h.StatusWord;
        return b;
    }

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public static Baseline Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Baseline>(json, Options) ?? throw new FormatException("Baseline file is empty.");
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Baseline file is not valid: {ex.Message}", ex);
        }
    }

    public void Save(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, ToJson());
    }

    public static Baseline Load(string path) => Parse(File.ReadAllText(path));

    /// <summary>%LOCALAPPDATA%\EventTriage\baselines\COMPUTER.json</summary>
    public static string DefaultPath(string settingsDirectory, string computer)
    {
        var name = new string(computer.Trim().ToUpperInvariant()
            .Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_').ToArray());
        return Path.Combine(settingsDirectory, "baselines", name + ".json");
    }
}

public sealed class BaselineEntry
{
    public string Label { get; set; } = "";
    public int Count { get; set; }
    public DateTime LastSeen { get; set; }
    public bool Flagged { get; set; }
}
