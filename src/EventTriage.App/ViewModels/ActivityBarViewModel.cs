using EventTriage.Core.Analysis;
using EventTriage.Core.Models;

namespace EventTriage.App.ViewModels;

/// <summary>One bar in the Overview's activity strip: its height, colour and the dots above it.</summary>
public sealed class ActivityBarViewModel(ActivityBucket bucket, double fraction, string startText, string endText)
{
    public ActivityBucket Bucket { get; } = bucket;

    /// <summary>"Tue 14:00 to Tue 15:00", for the Events filter when the bar is clicked.</summary>
    public string RangeText => $"{startText} to {endText}";

    /// <summary>Bar height in pixels (the strip is 48 high). A slice with any event gets at least a sliver.</summary>
    public double BarHeight => Bucket.Events == 0 ? 0 : Math.Max(4, 48 * fraction);

    /// <summary>Red or amber when a flagged event is in this slice; null (neutral) for unflagged errors only.</summary>
    public StatusColor? Status => Bucket.Worst;

    public bool HasBoot => Bucket.Marks.Any(m => m.Kind == ActivityMarkKind.Boot);
    public bool HasCrash => Bucket.Marks.Any(m => m.Kind == ActivityMarkKind.Crash);
    public bool HasUpdate => Bucket.Marks.Any(m => m.Kind == ActivityMarkKind.Update);

    public string ToolTipText
    {
        get
        {
            var lines = new List<string> { RangeText };
            lines.Add(Bucket.Events switch { 0 => "No error events", 1 => "1 error event", var n => $"{n} error events" } +
                      (Bucket.Flagged > 0 ? $" ({Bucket.Flagged} flagged)" : ""));
            lines.AddRange(Bucket.Marks.Select(m => $"{m.Time:HH:mm}  {m.Text}"));
            if (Bucket.Events > 0) lines.Add("Click to see these events");
            return string.Join("\n", lines);
        }
    }
}
