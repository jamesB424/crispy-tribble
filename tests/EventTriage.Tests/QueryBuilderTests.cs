using System.Xml.Linq;
using EventTriage.Core.Queries;

namespace EventTriage.Tests;

public class QueryBuilderTests
{
    [Fact]
    public void Builds_level_xpath_for_24_hours()
    {
        var xpath = EventQueryBuilder.BuildXPath(EventQueryBuilder.LevelCondition([2, 1]), TimeSpan.FromHours(24));
        Assert.Equal("*[System[(Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= 86400000]]]", xpath);
    }

    [Fact]
    public void Thirty_days_does_not_overflow()
    {
        Assert.Contains("<= 2592000000", EventQueryBuilder.BuildXPath("Level=1", TimeSpan.FromDays(30)));
    }

    [Fact]
    public void Structured_query_is_valid_xml_with_escaped_operators()
    {
        var xml = EventQueryBuilder.BuildStructuredQuery("System", TimeSpan.FromHours(1), [1, 2], [41, 6008]);
        var doc = XDocument.Parse(xml);
        var selects = doc.Descendants("Select").ToList();
        Assert.Equal(2, selects.Count);
        Assert.All(selects, s => Assert.Equal("System", s.Attribute("Path")!.Value));
        Assert.Contains("<=", selects[0].Value); // unescaped once parsed
        Assert.Contains("&lt;=", xml);
        Assert.Contains("EventID=41 or EventID=6008", selects[1].Value);
    }

    [Fact]
    public void Security_query_uses_only_event_ids()
    {
        var doc = XDocument.Parse(EventQueryBuilder.BuildStructuredQuery("Security", TimeSpan.FromHours(24), null, [4740, 4625]));
        var select = Assert.Single(doc.Descendants("Select"));
        Assert.DoesNotContain("Level", select.Value);
        Assert.Contains("(EventID=4625 or EventID=4740)", select.Value);
    }

    [Fact]
    public void Many_event_ids_are_split_into_chunks()
    {
        var ids = Enumerable.Range(1, 40).ToList();
        var doc = XDocument.Parse(EventQueryBuilder.BuildStructuredQuery("System", TimeSpan.FromHours(1), null, ids));
        var selects = doc.Descendants("Select").ToList();
        Assert.Equal(3, selects.Count);
        Assert.All(selects, s => Assert.True(s.Value.Split(" or ").Length <= EventQueryBuilder.MaxIdsPerSelect));
    }

    [Fact]
    public void Empty_query_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => EventQueryBuilder.BuildStructuredQuery("System", TimeSpan.FromHours(1), [], []));
    }

    [Fact]
    public void Log_name_is_escaped()
    {
        var xml = EventQueryBuilder.BuildStructuredQuery("A&B", TimeSpan.FromHours(1), [1], null);
        Assert.Equal("A&B", XDocument.Parse(xml).Descendants("Query").Single().Attribute("Path")!.Value);
    }
}
