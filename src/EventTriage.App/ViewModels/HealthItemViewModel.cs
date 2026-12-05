using EventTriage.Core.Health;
using EventTriage.Core.Models;

namespace EventTriage.App.ViewModels;

/// <summary>A health chip on the dashboard (free space, SMART, pending reboot...).</summary>
public sealed class HealthItemViewModel(HealthCheck model)
{
    public HealthCheck Model { get; } = model;
    public string Name => Model.Name;
    public string Value => Model.Value;
    public bool IsUnknown => Model.Status is null;
    public string Title => Model.Text;
    public string Glyph => Glyphs.ForHealth(Model.Name);
    public string? Detail => string.IsNullOrWhiteSpace(Model.Detail) ? null : Model.Detail;
    public string? Fix => string.IsNullOrWhiteSpace(Model.Fix) ? null : Model.Fix;

    /// <summary>Unknown checks are drawn grey; StatusColor drives the coloured dot otherwise.</summary>
    public StatusColor Status => Model.Status ?? StatusColor.Green;

    public string ToolTipText =>
        string.Join("\n", new[] { $"{Model.Name}: {Model.Value} ({Model.StatusWord})", Model.Detail, Model.Fix is null ? null : "Fix: " + Model.Fix }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
}
