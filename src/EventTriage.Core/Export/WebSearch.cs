namespace EventTriage.Core.Export;

/// <summary>
/// "Search this error online": a web search for the event source and ID only. Nothing from the event's message,
/// the computer or the user goes into the address, so no customer data leaves the PC.
/// </summary>
public static class WebSearch
{
    public static string QueryFor(string provider, int eventId)
    {
        var name = provider.StartsWith("Microsoft-Windows-", StringComparison.OrdinalIgnoreCase) ? provider["Microsoft-Windows-".Length..] : provider;
        return $"\"{name}\" event ID {eventId}";
    }

    public static string UrlFor(string provider, int eventId) =>
        "https://www.google.com/search?q=" + Uri.EscapeDataString(QueryFor(provider, eventId));
}
