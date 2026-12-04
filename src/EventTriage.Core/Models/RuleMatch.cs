namespace EventTriage.Core.Models;

/// <summary>The result of an event matching a rule.</summary>
public sealed record RuleMatch(TriageRule Rule, string? Details)
{
    public string Category => Rule.Category;
    public RuleSeverity Severity => Rule.Severity;
    public string Title => Rule.DisplayTitle;
    public string Explanation => Rule.Explanation;
}
