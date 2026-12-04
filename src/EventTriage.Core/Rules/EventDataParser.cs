using System.Xml;
using System.Xml.Linq;

namespace EventTriage.Core.Rules;

/// <summary>Event payload pulled out of the event XML (EventData/Data or UserData).</summary>
public sealed class EventData
{
    public static readonly EventData Empty = new(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), []);

    public EventData(IReadOnlyDictionary<string, string> named, IReadOnlyList<string> ordered)
    {
        Named = named;
        Ordered = ordered;
    }

    /// <summary>Data items that have a Name attribute (e.g. TargetUserName).</summary>
    public IReadOnlyDictionary<string, string> Named { get; }

    /// <summary>All data items in document order, named or not.</summary>
    public IReadOnlyList<string> Ordered { get; }

    public string? Get(string name) => Named.TryGetValue(name, out var v) ? v : null;
}

/// <summary>Parses EventData from event XML. Never throws: malformed XML gives <see cref="EventData.Empty"/>.</summary>
public static class EventDataParser
{
    public static EventData Parse(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return EventData.Empty;

        XDocument doc;
        try
        {
            doc = XDocument.Parse(xml);
        }
        catch (XmlException)
        {
            return EventData.Empty;
        }

        var named = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<string>();

        var eventData = doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "EventData");
        if (eventData is not null)
        {
            foreach (var data in eventData.Elements().Where(e => e.Name.LocalName == "Data"))
            {
                var value = TextCleanup.StripBidiMarks(data.Value).Trim();
                ordered.Add(value);
                var name = data.Attribute("Name")?.Value;
                if (!string.IsNullOrEmpty(name)) named[name] = value;
            }
        }
        else
        {
            // UserData events (e.g. 1102) put fields one level down inside a provider-specific element.
            var userData = doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "UserData");
            var container = userData?.Elements().FirstOrDefault();
            if (container is not null)
            {
                foreach (var field in container.Elements())
                {
                    var value = TextCleanup.StripBidiMarks(field.Value).Trim();
                    ordered.Add(value);
                    named[field.Name.LocalName] = value;
                }
            }
        }

        return new EventData(named, ordered);
    }
}
