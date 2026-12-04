using System.Net;
using System.Text;
using EventTriage.Core.Models;

namespace EventTriage.Tests;

internal static class TestData
{
    public static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Local);

    public static TriageEvent Event(
        string provider,
        int id,
        string log = "System",
        EventLevelKind level = EventLevelKind.Error,
        DateTime? time = null,
        string? legacySource = null,
        string message = "Test message",
        string? xml = null) => new()
        {
            LogName = log,
            ProviderName = provider,
            EventSourceName = legacySource,
            EventId = id,
            Level = level,
            TimeCreated = time ?? Now,
            MachineName = "PC01",
            Message = message,
            Xml = xml ?? "",
        };

    /// <summary>Builds event XML in the same shape EventRecord.ToXml() produces.</summary>
    public static string Xml(string provider, int id, IEnumerable<(string? Name, string Value)> data)
    {
        var sb = new StringBuilder();
        sb.Append("<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System>");
        sb.Append($"<Provider Name='{provider}'/><EventID>{id}</EventID></System><EventData>");
        foreach (var (name, value) in data)
        {
            sb.Append(name is null ? "<Data>" : $"<Data Name='{name}'>");
            sb.Append(WebUtility.HtmlEncode(value));
            sb.Append("</Data>");
        }
        sb.Append("</EventData></Event>");
        return sb.ToString();
    }

    public static string FailedLogonXml(string user = "jsmith", string domain = "CONTOSO", string logonType = "3", string ip = "203.0.113.7") =>
        Xml("Microsoft-Windows-Security-Auditing", 4625,
        [
            ("SubjectUserSid", "S-1-0-0"),
            ("TargetUserName", user),
            ("TargetDomainName", domain),
            ("Status", "0xc000006d"),
            ("LogonType", logonType),
            ("WorkstationName", "WS-17"),
            ("IpAddress", ip),
            ("IpPort", "51234"),
        ]);

    public static TriageEvent FailedLogon(string user = "jsmith", string ip = "203.0.113.7", DateTime? time = null) =>
        Event("Microsoft-Windows-Security-Auditing", 4625, log: "Security", level: EventLevelKind.AuditFailure,
            time: time, xml: FailedLogonXml(user: user, ip: ip));
}
