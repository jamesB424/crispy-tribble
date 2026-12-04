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
    public static string BuildXPath(string condition, TimeSpan window)
    {
        if (window <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(window), "Window must be positive.");
        var ms = ((long)window.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
        return $"*[System[({condition}) and TimeCreated[timediff(@SystemTime) <= {ms}]]]";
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
        IEnumerable<string>? extraConditions = null)
    {
        if (string.IsNullOrWhiteSpace(logName)) throw new ArgumentException("Log name is required.", nameof(logName));

        var selects = new List<string>();
        var levelList = levels?.ToList() ?? [];
        if (levelList.Count > 0) selects.Add(BuildXPath(LevelCondition(levelList), window));

        var idList = eventIds?.Distinct().Order().ToList() ?? [];
        foreach (var chunk in idList.Chunk(MaxIdsPerSelect))
            selects.Add(BuildXPath(EventIdCondition(chunk), window));

        foreach (var condition in extraConditions ?? [])
            selects.Add(BuildXPath(condition, window));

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
