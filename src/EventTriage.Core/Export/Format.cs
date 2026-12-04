using System.Globalization;

namespace EventTriage.Core.Export;

/// <summary>Shared formatting for exports so CSV, HTML and the ticket summary agree.</summary>
public static class Format
{
    public const string DateTimePattern = "yyyy-MM-dd HH:mm:ss";

    public static string Timestamp(DateTime value) => value.ToString(DateTimePattern, CultureInfo.InvariantCulture);

    public static string Timestamp(DateTime? value) => value is DateTime v ? Timestamp(v) : "-";

    /// <summary>"3d 4h 12m", "5h 2m", "14m".</summary>
    public static string Duration(TimeSpan? value)
    {
        if (value is not TimeSpan t) return "Unknown";
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays}d {t.Hours}h {t.Minutes}m";
        if (t.TotalHours >= 1) return $"{t.Hours}h {t.Minutes}m";
        return $"{t.Minutes}m";
    }
}
