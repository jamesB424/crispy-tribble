using EventTriage.Core.Models;

namespace EventTriage.Core.Analysis;

/// <summary>What happened in one slice of the scan window, for the Overview's activity strip.</summary>
public sealed record ActivityBucket(DateTime Start, DateTime End, int Events, int Flagged, StatusColor? Worst, IReadOnlyList<ActivityMark> Marks)
{
    public bool IsEmpty => Events == 0 && Marks.Count == 0;
}

/// <summary>A dot above the bars: a boot, a crash or an installed update.</summary>
public enum ActivityMarkKind { Boot, Crash, Update }

public sealed record ActivityMark(ActivityMarkKind Kind, DateTime Time, string Text);

/// <summary>Splits the scan window into equal slices and counts events, crashes, boots and updates in each.</summary>
public static class ActivityStrip
{
    /// <summary>
    /// 24 hourly bars for a day, one per day for a week or month, and a sensible split for anything else.
    /// </summary>
    public static int BucketCountFor(TimeWindow window)
    {
        var span = window.Duration - window.EndOffset;
        if (span <= TimeSpan.FromHours(2)) return 12;                 // 5- or 10-minute bars
        if (span <= TimeSpan.FromHours(48)) return Math.Clamp((int)Math.Ceiling(span.TotalHours), 6, 48);
        if (span <= TimeSpan.FromDays(45)) return Math.Clamp((int)Math.Ceiling(span.TotalDays), 3, 45);
        return 30;
    }

    public static IReadOnlyList<ActivityBucket> Build(TriageResult result, int? buckets = null)
    {
        var n = Math.Max(1, buckets ?? BucketCountFor(result.Window));
        var end = result.Window.EndAt(result.CollectedAt);
        var start = result.Window.StartAt(result.CollectedAt);
        if (end <= start) end = start + TimeSpan.FromMinutes(1);
        var size = (end - start) / n;

        int IndexOf(DateTime t)
        {
            if (t < start || t > end) return -1;
            var i = (int)((t - start).Ticks / Math.Max(1, size.Ticks));
            return Math.Clamp(i, 0, n - 1);
        }

        var counts = new int[n];
        var flagged = new int[n];
        var worst = new StatusColor?[n];
        var marks = Enumerable.Range(0, n).Select(_ => new List<ActivityMark>()).ToArray();

        foreach (var e in result.Events)
        {
            var i = IndexOf(e.TimeCreated);
            if (i < 0) continue;
            counts[i]++;
            if (e.Flag is { } f)
            {
                flagged[i]++;
                var s = TriageAnalyzer.StatusFor(f.Severity);
                if (worst[i] is null || s > worst[i]) worst[i] = s;
            }
        }

        foreach (var t in result.Timeline)
        {
            ActivityMarkKind? kind = t.Kind switch
            {
                "Boot" => ActivityMarkKind.Boot,
                "Blue screen" or "Unexpected restart" => ActivityMarkKind.Crash,
                "Update installed" => ActivityMarkKind.Update,
                _ => null,
            };
            if (kind is null) continue;
            var i = IndexOf(t.Time);
            if (i < 0) continue;
            // One dot per kind per bar is enough to read at a glance.
            if (marks[i].Any(m => m.Kind == kind)) continue;
            marks[i].Add(new ActivityMark(kind.Value, t.Time, t.Text));
        }

        return Enumerable.Range(0, n)
            .Select(i => new ActivityBucket(start + size * i, start + size * (i + 1), counts[i], flagged[i], worst[i],
                marks[i].OrderBy(m => m.Kind).ToList()))
            .ToList();
    }
}
