using EventTriage.Core.Analysis;
using EventTriage.Core.Models;

namespace EventTriage.App.ViewModels;

/// <summary>One line of the timeline. Crashes, restarts and other trouble get a "Before this" link.</summary>
public sealed class TimelineRowViewModel(TimelineEntry entry)
{
    private static readonly HashSet<string> TroubleKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "Unexpected restart", "Blue screen", "Graphics hang", "App crash", "Hardware", "Disk", "Graphics", "Network", "Update failed",
    };

    public TimelineEntry Entry { get; } = entry;
    public DateTime Time => Entry.Time;
    public string Text => $"{Entry.Time:yyyy-MM-dd HH:mm}  {Entry.Kind,-18} {Entry.Text}" + (Entry.Count > 1 ? $"  ({Entry.CountText})" : "");
    public bool CanLookBack => Entry.Status is StatusColor.Red or StatusColor.Amber || TroubleKinds.Contains(Entry.Kind);
    public override string ToString() => Text;
}

/// <summary>One dot in the per-PC history on the Overview.</summary>
public sealed class HistoryDotViewModel(EventTriage.Core.History.HistoryEntry entry)
{
    public StatusColor Status => entry.Status;
    public string ToolTipText => $"{entry.At:ddd d MMM HH:mm}: {entry.Status}, {entry.Problems} thing(s) to fix, {entry.Errors} error event(s) ({entry.Window})";
}
