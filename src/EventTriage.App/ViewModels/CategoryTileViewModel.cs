using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using EventTriage.Core.Analysis;
using EventTriage.Core.Export;
using EventTriage.Core.Models;

namespace EventTriage.App.ViewModels;

/// <summary>A red/amber/green tile on the dashboard.</summary>
public sealed partial class CategoryTileViewModel(CategorySummary model) : ObservableObject
{
    public CategorySummary Model { get; } = model;
    public string Category => Model.Category;
    public int Count => Model.Count;
    public StatusColor Status => Model.Status;
    public string Glyph => Glyphs.ForCategory(Model.Category);
    public string LastSeenText => Model.LastSeen is null ? "None" : "Last " + Format.Timestamp(Model.LastSeen);

    /// <summary>Selected tiles filter the event list to that category.</summary>
    [ObservableProperty]
    private bool _isSelected;

    public string ToolTipText
    {
        get
        {
            if (Model.Issues.Count == 0) return $"{Category}: no matching events.";
            var sb = new StringBuilder();
            foreach (var i in Model.Issues)
            {
                sb.Append($"{i.Title}: {i.Count}x, last {Format.Timestamp(i.LastSeen)}");
                if (i.Escalated) sb.Append(" (above threshold)");
                sb.AppendLine();
            }
            sb.Append("Click to show only these events.");
            return sb.ToString();
        }
    }
}
