using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EventTriage.Core.Analysis;
using EventTriage.Core.Health;
using EventTriage.Core.Models;

namespace EventTriage.App.ViewModels;

/// <summary>
/// One card on the Overview: an icon, a one-line headline and the first sentence of the fix.
/// Click it for the full explanation and fix.
/// </summary>
public sealed partial class ProblemCardViewModel : ObservableObject
{
    public ProblemCardViewModel(Finding f)
    {
        Glyph = Glyphs.ForFinding(f.Title);
        Status = f.Severity;
        Title = f.Title;
        Detail = f.Detail;
        Fix = f.Fix;
        Time = f.Time;
        Kind = "Problem";
    }

    public ProblemCardViewModel(HealthCheck h)
    {
        Glyph = Glyphs.ForHealth(h.Name);
        Status = h.Status ?? StatusColor.Amber;
        Title = h.Text;
        Detail = h.Detail;
        Fix = h.Fix;
        Kind = "Health";
    }

    public string Glyph { get; }
    public StatusColor Status { get; }
    public string Title { get; }
    public string? Detail { get; }
    public string? Fix { get; }

    /// <summary>When it happened, for "What happened before this". Null for health checks and findings without a time.</summary>
    public DateTime? Time { get; }

    public bool HasTime => Time is not null;

    /// <summary>"Problem" (a finding) or "Health" (a health check that isn't fine).</summary>
    public string Kind { get; }

    /// <summary>The first sentence of the fix, so the card says what to do in one line.</summary>
    public string? ShortFix => FirstSentence(Fix);

    /// <summary>Buttons that open the right Windows tool (or make a safe fix). Empty for saved logs.</summary>
    public IReadOnlyList<FixAction> Actions { get; set; } = [];

    public bool HasActions => Actions.Count > 0;

    public bool HasMore => !string.IsNullOrWhiteSpace(Detail) || (Fix is not null && Fix != ShortFix);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCollapsed))]
    private bool _isExpanded;

    public bool IsCollapsed => !IsExpanded;

    [RelayCommand]
    private void Toggle() => IsExpanded = !IsExpanded;

    public static string? FirstSentence(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        for (var i = 0; i < t.Length - 1; i++)
        {
            // End at ". " but not inside "e.g. " or a version number.
            if (t[i] == '.' && t[i + 1] == ' ' && i > 3 && !t[..(i + 1)].EndsWith("e.g.", StringComparison.Ordinal) && !t[..(i + 1)].EndsWith("i.e.", StringComparison.Ordinal))
                return t[..(i + 1)];
        }
        return t;
    }
}
