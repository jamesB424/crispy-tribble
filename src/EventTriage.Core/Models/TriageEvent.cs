namespace EventTriage.Core.Models;

/// <summary>
/// A single collected event, decoupled from System.Diagnostics.Eventing.Reader so the
/// rule engine and exporters can be tested without Windows.
/// </summary>
public sealed class TriageEvent
{
    public required string LogName { get; init; }

    /// <summary>Provider name from the event XML, e.g. "Microsoft-Windows-Kernel-Power".</summary>
    public required string ProviderName { get; init; }

    /// <summary>Optional legacy EventSourceName attribute, e.g. "BugCheck" or "Service Control Manager".</summary>
    public string? EventSourceName { get; init; }

    public required int EventId { get; init; }

    public EventLevelKind Level { get; init; } = EventLevelKind.Unknown;

    public required DateTime TimeCreated { get; init; }

    public string MachineName { get; init; } = "";

    public long? RecordId { get; init; }

    /// <summary>Rendered message. May be a fallback string if the provider's message DLL is missing.</summary>
    public string Message { get; init; } = "";

    /// <summary>Raw event XML.</summary>
    public string Xml { get; init; } = "";

    /// <summary>The name shown in the grouped view. Prefers the legacy source name where the provider is generic.</summary>
    public string DisplaySource => string.IsNullOrWhiteSpace(EventSourceName) ? ProviderName : EventSourceName!;

    /// <summary>First line of the message, trimmed for list views.</summary>
    public string ShortMessage
    {
        get
        {
            var text = Message ?? "";
            var nl = text.IndexOfAny(['\r', '\n']);
            if (nl >= 0) text = text[..nl];
            text = text.Trim();
            return text.Length > 200 ? text[..197] + "..." : text;
        }
    }

    /// <summary>Set by the rule engine when the event matches a known-culprit rule.</summary>
    public RuleMatch? Flag { get; set; }

    /// <summary>Set when the event matches a known-harmless entry (and no culprit rule).</summary>
    public IgnoreRule? Ignored { get; set; }
}
