using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Tests;

public class MachineInfoTests
{
    [Theory]
    [InlineData("Windows 10 Pro", "23H2", "22631", 4460, "Windows 11 Pro 23H2", "22631.4460")]
    [InlineData("Windows 10 Enterprise", "22H2", "19045", 5131, "Windows 10 Enterprise 22H2", "19045.5131")]
    [InlineData("Windows Server 2022 Standard", null, "20348", null, "Windows Server 2022 Standard", "20348")]
    [InlineData(null, null, null, null, "Windows", "Unknown")]
    public void Os_description(string? product, string? display, string? build, int? ubr, string expectedName, string expectedBuild)
    {
        var (name, b) = OsVersion.Describe(product, display, build, ubr);
        Assert.Equal(expectedName, name);
        Assert.Equal(expectedBuild, b);
    }

    [Theory]
    [InlineData("<Event><System><Provider Name='Microsoft-Windows-WER-SystemErrorReporting' Guid='{x}' EventSourceName='BugCheck'/></System></Event>", "BugCheck")]
    [InlineData("<Event><System><Provider Name=\"disk\"/></System></Event>", null)]
    [InlineData("", null)]
    public void Event_source_name_from_xml(string xml, string? expected) =>
        Assert.Equal(expected, EventXml.GetEventSourceName(xml));
}
