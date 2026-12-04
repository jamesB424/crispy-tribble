using System.Text.RegularExpressions;

namespace EventTriage.Core.Rules;

/// <summary>Cheap lookups in event XML without a full parse.</summary>
public static partial class EventXml
{
    [GeneratedRegex("""<Provider\b[^>]*\bEventSourceName\s*=\s*(['"])(?<v>[^'"]*)\1""", RegexOptions.CultureInvariant)]
    private static partial Regex EventSourceNameRegex();

    /// <summary>The legacy EventSourceName attribute (e.g. "BugCheck"), or null.</summary>
    public static string? GetEventSourceName(string? xml)
    {
        if (string.IsNullOrEmpty(xml)) return null;
        var m = EventSourceNameRegex().Match(xml);
        return m.Success && m.Groups["v"].Value.Length > 0 ? m.Groups["v"].Value : null;
    }
}
