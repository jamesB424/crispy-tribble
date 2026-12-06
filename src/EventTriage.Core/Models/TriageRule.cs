using System.Text.Json.Serialization;

namespace EventTriage.Core.Models;

/// <summary>Which events a rule or ignore entry applies to. Shared by <see cref="TriageRule"/> and <see cref="IgnoreRule"/>.</summary>
public abstract class EventMatcher
{
    /// <summary>Single source/provider name. Combined with <see cref="Sources"/>.</summary>
    [JsonPropertyName("source")]
    public string? Source { get; set; }

    /// <summary>Several source/provider names that share the same rule (e.g. storahci and stornvme).</summary>
    [JsonPropertyName("sources")]
    public List<string>? Sources { get; set; }

    [JsonPropertyName("eventIds")]
    public List<int> EventIds { get; set; } = [];

    /// <summary>Match every event ID from the source(s), e.g. all errors from a vendor's display driver.</summary>
    [JsonPropertyName("anyEventId")]
    public bool AnyEventId { get; set; }

    /// <summary>Optional log restriction ("System", "Application", "Security"). Null matches any log.</summary>
    [JsonPropertyName("log")]
    public string? Log { get; set; }

    /// <summary>
    /// Optional level filter, e.g. ["Critical", "Error", "Warning"]. Some providers log the same ID at
    /// Information level for good news (Ntfs 98 "volume is healthy"), so this keeps those out.
    /// </summary>
    [JsonPropertyName("levels")]
    public List<EventLevelKind>? Levels { get; set; }

    /// <summary>
    /// Optional text filter: the event's message or data must contain at least one of these (case-insensitive),
    /// e.g. ["OUTLOOK.EXE", "WINWORD.EXE"] to single out Office crashes.
    /// </summary>
    [JsonPropertyName("messageContains")]
    public List<string>? MessageContains { get; set; }

    /// <summary>
    /// Optional EventData filters: every named item must match its regular expression (case-insensitive),
    /// e.g. {"BugcheckCode": "^0$"}. Use "#0", "#1"... for unnamed items by position.
    /// </summary>
    [JsonPropertyName("data")]
    public Dictionary<string, string>? Data { get; set; }

    /// <summary>Optional exclusions: the entry does not apply if any of these EventData items match.</summary>
    [JsonPropertyName("notData")]
    public Dictionary<string, string>? NotData { get; set; }

    [JsonIgnore]
    public IEnumerable<string> AllSources =>
        (Sources ?? []).Concat(string.IsNullOrWhiteSpace(Source) ? [] : [Source!]).Where(s => !string.IsNullOrWhiteSpace(s));
}

/// <summary>One known-culprit entry in rules.json.</summary>
public sealed class TriageRule : EventMatcher
{
    [JsonPropertyName("category")]
    public string Category { get; set; } = "";

    [JsonPropertyName("severity")]
    public RuleSeverity Severity { get; set; } = RuleSeverity.Medium;

    /// <summary>Short label for the badge/summary, e.g. "Disk bad block".</summary>
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("explanation")]
    public string Explanation { get; set; } = "";

    /// <summary>Optional suggested fix / next step, shown in the detail pane, ticket summary and reports.</summary>
    [JsonPropertyName("fix")]
    public string? Fix { get; set; }

    /// <summary>
    /// Optional detail template filled from the event's EventData, e.g.
    /// "Account {TargetDomainName}\\{TargetUserName}, logon type {LogonType|logonType}, from {IpAddress}".
    /// Use {#0} for unnamed data items by position.
    /// </summary>
    [JsonPropertyName("details")]
    public string? Details { get; set; }

    /// <summary>If the number of matching events reaches this count, the category is shown as red.</summary>
    [JsonPropertyName("escalateAtCount")]
    public int? EscalateAtCount { get; set; }

    [JsonIgnore]
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? Category : Title!;
}

/// <summary>
/// A "known harmless" entry: matching events are hidden from the dashboard, the grouped list and the
/// ticket summary (they're still counted, and can be shown with "Show harmless").
/// A known-culprit rule always wins over an ignore entry.
/// </summary>
public sealed class IgnoreRule : EventMatcher
{
    /// <summary>Why it's safe to ignore, shown when hidden events are displayed.</summary>
    [JsonPropertyName("reason")]
    public string Reason { get; set; } = "";

    [JsonIgnore]
    public string Label => $"{AllSources.FirstOrDefault()} {string.Join("/", EventIds)}";
}

/// <summary>Root object of rules.json.</summary>
public sealed class RuleSet
{
    /// <summary>
    /// True: this file only adds to the rules built into the exe (its entries come first, so they win).
    /// False: it replaces them, as a full copy of the rules (the way rules.json worked before 1.7.1).
    /// </summary>
    [JsonPropertyName("addToBuiltIn")]
    public bool AddToBuiltIn { get; set; }

    [JsonPropertyName("rules")]
    public List<TriageRule> Rules { get; set; } = [];

    /// <summary>Known-harmless events to hide.</summary>
    [JsonPropertyName("ignore")]
    public List<IgnoreRule> Ignore { get; set; } = [];

    /// <summary>Category display order. Categories not listed here appear after, in rule order.</summary>
    [JsonPropertyName("categoryOrder")]
    public List<string>? CategoryOrder { get; set; }

    [JsonIgnore]
    public IReadOnlyList<string> Categories
    {
        get
        {
            var ordered = new List<string>();
            foreach (var c in (CategoryOrder ?? []).Concat(Rules.Select(r => r.Category)))
            {
                if (!string.IsNullOrWhiteSpace(c) && !ordered.Contains(c, StringComparer.OrdinalIgnoreCase))
                    ordered.Add(c);
            }
            return ordered;
        }
    }
}
