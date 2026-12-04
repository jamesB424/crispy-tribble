namespace EventTriage.Core.Models;

/// <summary>The look-back windows offered in the UI.</summary>
public sealed record TimeWindow(string Label, TimeSpan Duration)
{
    public static readonly TimeWindow OneHour = new("Last 1 hour", TimeSpan.FromHours(1));
    public static readonly TimeWindow OneDay = new("Last 24 hours", TimeSpan.FromHours(24));
    public static readonly TimeWindow SevenDays = new("Last 7 days", TimeSpan.FromDays(7));
    public static readonly TimeWindow ThirtyDays = new("Last 30 days", TimeSpan.FromDays(30));

    public static IReadOnlyList<TimeWindow> All { get; } = [OneHour, OneDay, SevenDays, ThirtyDays];

    public override string ToString() => Label;
}
