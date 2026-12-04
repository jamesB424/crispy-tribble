using System.Text.Json.Serialization;

namespace EventTriage.Core.Models;

/// <summary>One entry in rules.json.</summary>
public sealed class TriageRule
{
    /// <summary>Single source/provider name. Combined with <see cref="Sources"/>.</summary>
    [JsonPropertyName("source")]
    public string? Source { get; set; }

    /// <summary>Several source/provider names that share the same rule (e.g. storahci and stornvme).</summary>
    [JsonPropertyName("sources")]
    public List<string>? Sources { get; set; }

    [JsonPropertyName("eventIds")]
    public List<int> EventIds { get; set; } = [];

    /// <summary>Optional log restriction ("System", "Application", "Security"). Null matches any log.</summary>
    [JsonPropertyName("log")]
    public string? Log { get; set; }

    [JsonPropertyName("category")]
    public string Category { get; set; } = "";

    [JsonPropertyName("severity")]
    public RuleSeverity Severity { get; set; } = RuleSeverity.Medium;

    /// <summary>Short label for the badge/summary, e.g. "Disk bad block".</summary>
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("explanation")]
    public string Explanation { get; set; } = "";

    /// <summary>
    /// Optional detail template filled from the event's EventData, e.g.
    /// "Account {TargetDomainName}\\{TargetUserName}, logon type {LogonType|logonType}, from {IpAddress}".
    /// Use {#0} for unnamed data items by position.
    /// </summary>
    [JsonPropertyName("details")]
    public string? Details { get; set; }

    /// <summary>
    /// Optional level filter, e.g. ["Critical", "Error", "Warning"]. Some providers log the same ID at
    /// Information level for good news (Ntfs 98 "volume is healthy"), so this keeps those out.
    /// </summary>
    [JsonPropertyName("levels")]
    public List<EventLevelKind>? Levels { get; set; }

    /// <summary>If the number of matching events reaches this count, the category is shown as red.</summary>
    [JsonPropertyName("escalateAtCount")]
    public int? EscalateAtCount { get; set; }

    [JsonIgnore]
    public IEnumerable<string> AllSources =>
        (Sources ?? []).Concat(string.IsNullOrWhiteSpace(Source) ? [] : [Source!]).Where(s => !string.IsNullOrWhiteSpace(s));

    [JsonIgnore]
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? Category : Title!;
}

/// <summary>Root object of rules.json.</summary>
public sealed class RuleSet
{
    [JsonPropertyName("rules")]
    public List<TriageRule> Rules { get; set; } = [];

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
