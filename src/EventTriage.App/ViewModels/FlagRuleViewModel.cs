using CommunityToolkit.Mvvm.ComponentModel;
using EventTriage.Core.Models;

namespace EventTriage.App.ViewModels;

/// <summary>The "Flag this" dialog: which category, how serious, and what to call it.</summary>
public sealed partial class FlagRuleViewModel : ObservableObject
{
    public FlagRuleViewModel(string source, int eventId, IReadOnlyList<string> categories)
    {
        Source = source;
        EventId = eventId;
        Categories = categories;
        Category = categories.FirstOrDefault(c => c.Equals("Other", StringComparison.OrdinalIgnoreCase)) ?? categories.FirstOrDefault() ?? "Other";
        Title = $"{source} {eventId}";
    }

    public string Source { get; }
    public int EventId { get; }
    public string Heading => $"Flag every {Source} event {EventId} as a known problem";
    public IReadOnlyList<string> Categories { get; }
    public IReadOnlyList<RuleSeverity> Severities { get; } = [RuleSeverity.Low, RuleSeverity.Medium, RuleSeverity.High, RuleSeverity.Critical];

    [ObservableProperty]
    private string _category;

    [ObservableProperty]
    private RuleSeverity _severity = RuleSeverity.Medium;

    [ObservableProperty]
    private string _title;

    [ObservableProperty]
    private string _explanation = "";

    [ObservableProperty]
    private string _fix = "";
}
