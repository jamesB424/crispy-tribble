using EventTriage.Core.Rules;

namespace EventTriage.Tests;

public class EventDataTests
{
    [Fact]
    public void Parses_named_and_positional_data()
    {
        var data = EventDataParser.Parse(TestData.FailedLogonXml());
        Assert.Equal("jsmith", data.Get("TargetUserName"));
        Assert.Equal("jsmith", data.Get("targetusername"));
        Assert.Equal("S-1-0-0", data.Ordered[0]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("<Event><EventData><Data>unterminated")]
    [InlineData("not xml at all")]
    public void Malformed_xml_gives_empty_data(string? xml)
    {
        var data = EventDataParser.Parse(xml);
        Assert.Empty(data.Ordered);
    }

    [Fact]
    public void Reads_user_data_events()
    {
        var xml = "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System/><UserData>" +
                  "<LogFileCleared xmlns='x'><SubjectUserName>admin</SubjectUserName></LogFileCleared></UserData></Event>";
        Assert.Equal("admin", EventDataParser.Parse(xml).Get("SubjectUserName"));
    }

    [Fact]
    public void Template_marks_missing_fields_with_dash()
    {
        var data = EventDataParser.Parse(TestData.Xml("x", 1, [("A", "one")]));
        Assert.Equal("one / -", DetailTemplate.Render("{A} / {B}", data));
    }

    [Fact]
    public void Template_returns_null_when_nothing_matched()
    {
        Assert.Null(DetailTemplate.Render("{A} / {#4}", EventTriage.Core.Rules.EventData.Empty));
    }

    [Theory]
    [InlineData("2", "2 (Interactive)")]
    [InlineData("10", "10 (RemoteInteractive/RDP)")]
    [InlineData("99", "99")]
    [InlineData("abc", "abc")]
    public void Logon_type_names(string raw, string expected) =>
        Assert.Equal(expected, DetailTemplate.LogonTypeName(raw));
}
