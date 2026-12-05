using System.Globalization;
using System.Security;
using System.Text;

namespace EventTriage.Core.Queries;

/// <summary>
/// Builds the structured XML queries passed to EventLogQuery. Kept platform-neutral so it can be unit tested.
/// </summary>
public static class EventQueryBuilder
{
    /// <summary>
    /// The event log XPath engine rejects expressions with too many clauses, so event IDs are split
    /// into several &lt;Select&gt; elements of at most this many IDs.
    /// </summary>
    public const int MaxIdsPerSelect = 15;

    /// <summary>XPath for one time-bounded condition, e.g. *[System[(Level=1 or Level=2) and TimeCreated[...]]].</summary>
    public static string BuildXPath(string condition, TimeSpan window) => BuildXPath(condition, window, TimeSpan.Zero);

    /// <summary>
    /// As above, for a window that ends <paramref name="endOffset"/> before now (a custom date range).
    /// A null <paramref name="window"/> means no time limit (used for saved .evtx files).
    /// </summary>
    public static string BuildXPath(string condition, TimeSpan? window, TimeSpan endOffset)
    {
        if (window is null) return $"*[System[({condition})]]";
        if (window <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(window), "Window must be positive.");
        var ms = ((long)window.Value.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
        if (endOffset <= TimeSpan.Zero)
            return $"*[System[({condition}) and TimeCreated[timediff(@SystemTime) <= {ms}]]]";
        var endMs = ((long)endOffset.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
        return $"*[System[({condition}) and TimeCreated[timediff(@SystemTime) <= {ms} and timediff(@SystemTime) >= {endMs}]]]";
    }

    public static string LevelCondition(IEnumerable<int> levels) =>
        string.Join(" or ", levels.Distinct().Order().Select(l => $"Level={l}"));

    public static string EventIdCondition(IEnumerable<int> ids) =>
        string.Join(" or ", ids.Distinct().Order().Select(id => $"EventID={id}"));

    /// <summary>
    /// Builds a structured query for one log. Events are returned if they match <paramref name="levels"/>
    /// OR any of <paramref name="eventIds"/> (so rule events logged as Warning, such as WHEA 19 or DNS 1014,
    /// are still collected).
    /// </summary>
    /// <param name="extraConditions">More System[] conditions, each its own select, e.g. "Provider[@Name='User32'] and (EventID=1074)".</param>
    public static string BuildStructuredQuery(string logName, TimeSpan window, IEnumerable<int>? levels, IEnumerable<int>? eventIds,
        IEnumerable<string>? extraConditions = null) =>
        BuildStructuredQuery(logName, window, TimeSpan.Zero, levels, eventIds, extraConditions);

    /// <summary>
    /// The general form. <paramref name="logName"/> may be a saved log file as "file://C:\path\System.evtx";
    /// <paramref name="window"/> null means no time limit.
    /// </summary>
    public static string BuildStructuredQuery(string logName, TimeSpan? window, TimeSpan endOffset, IEnumerable<int>? levels, IEnumerable<int>? eventIds,
        IEnumerable<string>? extraConditions = null)
    {
        if (string.IsNullOrWhiteSpace(logName)) throw new ArgumentException("Log name is required.", nameof(logName));

        var selects = new List<string>();
        var levelList = levels?.ToList() ?? [];
        if (levelList.Count > 0) selects.Add(BuildXPath(LevelCondition(levelList), window, endOffset));

        var idList = eventIds?.Distinct().Order().ToList() ?? [];
        foreach (var chunk in idList.Chunk(MaxIdsPerSelect))
            selects.Add(BuildXPath(EventIdCondition(chunk), window, endOffset));

        foreach (var condition in extraConditions ?? [])
            selects.Add(BuildXPath(condition, window, endOffset));

        if (selects.Count == 0)
            throw new ArgumentException("A query needs at least one level or event ID.");

        var path = SecurityElement.Escape(logName);
        var sb = new StringBuilder();
        sb.Append("<QueryList><Query Id=\"0\" Path=\"").Append(path).Append("\">");
        foreach (var xpath in selects)
            sb.Append("<Select Path=\"").Append(path).Append("\">").Append(SecurityElement.Escape(xpath)).Append("</Select>");
        sb.Append("</Query></QueryList>");
        return sb.ToString();
    }
}

