namespace EventTriage.Core.Models;

/// <summary>
/// The look-back window for a scan: events from <see cref="Duration"/> ago up to <see cref="EndOffset"/> ago
/// (zero means "up to now"). "Since last boot" and "Custom range" are placeholders in the UI and are turned into
/// a concrete window with <see cref="SinceBootAt"/> or <see cref="Between"/> when a scan starts.
/// </summary>
public sealed record TimeWindow(string Label, TimeSpan Duration)
{
    public static readonly TimeWindow OneHour = new("Last 1 hour", TimeSpan.FromHours(1));
    public static readonly TimeWindow OneDay = new("Last 24 hours", TimeSpan.FromHours(24));
    public static readonly TimeWindow SevenDays = new("Last 7 days", TimeSpan.FromDays(7));
    public static readonly TimeWindow ThirtyDays = new("Last 30 days", TimeSpan.FromDays(30));

    /// <summary>Placeholder: resolved to the last boot time when the scan starts (24 hours if it isn't known).</summary>
    public static readonly TimeWindow SinceBoot = new("Since last boot", TimeSpan.FromHours(24)) { IsSinceBoot = true };

    /// <summary>Placeholder: the main window shows From/To date pickers while this is selected.</summary>
    public static readonly TimeWindow Custom = new("Custom range...", TimeSpan.FromHours(24)) { IsCustom = true };

    /// <summary>The fixed windows, for the CLI and the several-PCs window.</summary>
    public static IReadOnlyList<TimeWindow> All { get; } = [OneHour, OneDay, SevenDays, ThirtyDays];

    /// <summary>What the main window's drop-down offers.</summary>
    public static IReadOnlyList<TimeWindow> Choices { get; } = [OneHour, OneDay, SinceBoot, SevenDays, ThirtyDays, Custom];

    /// <summary>For the several-PCs window: everything except the custom range.</summary>
    public static IReadOnlyList<TimeWindow> FleetChoices { get; } = [OneHour, OneDay, SinceBoot, SevenDays, ThirtyDays];

    /// <summary>How long before now the window ends. Zero for every window except a custom range that ends in the past.</summary>
    public TimeSpan EndOffset { get; init; }

    public bool IsSinceBoot { get; init; }
    public bool IsCustom { get; init; }

    /// <summary>True for a placeholder that must be resolved before scanning.</summary>
    public bool NeedsResolving => (IsSinceBoot && Label == SinceBoot.Label) || IsCustom;

    public DateTime StartAt(DateTime now) => now - Duration;
    public DateTime EndAt(DateTime now) => now - EndOffset;

    public bool Contains(DateTime time, DateTime now) => time >= StartAt(now) && time <= EndAt(now);

    /// <summary>"Since last boot (3 Dec 08:14)". At least one minute, so a PC that just started still has a window.</summary>
    public static TimeWindow SinceBootAt(DateTime boot, DateTime now)
    {
        var span = now - boot;
        if (span < TimeSpan.FromMinutes(1)) span = TimeSpan.FromMinutes(1);
        return new TimeWindow($"Since last boot ({boot:d MMM HH:mm})", span) { IsSinceBoot = true };
    }

    /// <summary>From the start of <paramref name="from"/>'s day to the end of <paramref name="to"/>'s day (or now, if sooner).</summary>
    public static TimeWindow Between(DateTime from, DateTime to, DateTime now)
    {
        if (to.Date < from.Date) (from, to) = (to, from);
        var start = from.Date;
        var end = to.Date.AddDays(1).AddTicks(-1);
        if (end > now) end = now;
        if (start >= end) start = end - TimeSpan.FromMinutes(1); // a range wholly in the future
        var label = start.Date == end.Date ? $"{start:d MMM yyyy}" : $"{start:d MMM} to {end:d MMM yyyy}";
        return new TimeWindow(label, now - start) { EndOffset = now - end, IsCustom = false };
    }

    /// <summary>Turns the "Since last boot" placeholder into a real window; any other window is returned as is.</summary>
    public TimeWindow ResolveBoot(DateTime? lastBoot, DateTime now)
    {
        if (!(IsSinceBoot && NeedsResolving)) return this;
        return lastBoot is DateTime b && b <= now
            ? SinceBootAt(b, now)
            : OneDay with { Label = "Last 24 hours (last boot unknown)" };
    }

    /// <summary>The window a set of saved .evtx files covers: oldest to newest event, labelled with the file names.</summary>
    public static TimeWindow ForFiles(IReadOnlyList<string> fileNames, DateTime? oldest, DateTime? newest, DateTime now)
    {
        var names = fileNames.Count <= 2 ? string.Join(", ", fileNames) : $"{fileNames[0]} and {fileNames.Count - 1} more";
        var start = oldest ?? now;
        var end = newest ?? now;
        if (end > now) end = now;
        if (start >= end) start = end - TimeSpan.FromMinutes(1);
        return new TimeWindow($"Saved log: {names} ({start:d MMM yyyy} to {end:d MMM yyyy})", now - start) { EndOffset = now - end, IsFromFile = true };
    }

    public bool IsFromFile { get; init; }

    /// <summary>The label for use mid-sentence: "last 24 hours", "since last boot (5 Dec 08:14)", "3 Dec to 5 Dec 2026".</summary>
    public string InlineLabel => Label.StartsWith("Last ", StringComparison.Ordinal) || Label.StartsWith("Since ", StringComparison.Ordinal) || Label.StartsWith("Saved ", StringComparison.Ordinal)
        ? char.ToLowerInvariant(Label[0]) + Label[1..]
        : Label;

    /// <summary>"from the last 24 hours", "since last boot (5 Dec 08:14)", "from 3 Dec to 5 Dec 2026", "on 3 Dec 2026", "in the saved log ...".</summary>
    public string FromPhrase =>
        Label.StartsWith("Last ", StringComparison.Ordinal) ? "from the " + InlineLabel
        : Label.StartsWith("Since ", StringComparison.Ordinal) ? InlineLabel
        : Label.StartsWith("Saved log: ", StringComparison.Ordinal) ? "in the saved log " + Label["Saved log: ".Length..]
        : Label.Contains(" to ", StringComparison.Ordinal) ? "from " + Label
        : "on " + Label;

    public override string ToString() => Label;
}
