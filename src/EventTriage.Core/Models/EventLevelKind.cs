namespace EventTriage.Core.Models;

/// <summary>Normalised event level. Ordered so that a lower value is more severe.</summary>
public enum EventLevelKind
{
    Critical = 1,
    Error = 2,
    AuditFailure = 3,
    Warning = 4,
    Information = 5,
    AuditSuccess = 6,
    Verbose = 7,
    Unknown = 99,
}

public static class EventLevelKindExtensions
{
    /// <summary>Audit Failure keyword bit used by the Security log.</summary>
    public const long AuditFailureKeyword = 0x10000000000000;

    /// <summary>Audit Success keyword bit used by the Security log.</summary>
    public const long AuditSuccessKeyword = 0x20000000000000;

    /// <summary>Maps the raw ETW level (and keywords for Security events) to a <see cref="EventLevelKind"/>.</summary>
    public static EventLevelKind FromRaw(int? level, long? keywords = null)
    {
        if (keywords is long k)
        {
            if ((k & AuditFailureKeyword) != 0) return EventLevelKind.AuditFailure;
            if ((k & AuditSuccessKeyword) != 0 && (level is null or 0 or 4)) return EventLevelKind.AuditSuccess;
        }

        return level switch
        {
            1 => EventLevelKind.Critical,
            2 => EventLevelKind.Error,
            3 => EventLevelKind.Warning,
            0 or 4 => EventLevelKind.Information,
            5 => EventLevelKind.Verbose,
            _ => EventLevelKind.Unknown,
        };
    }

    public static string ToDisplay(this EventLevelKind kind) => kind switch
    {
        EventLevelKind.AuditFailure => "Audit Failure",
        EventLevelKind.AuditSuccess => "Audit Success",
        _ => kind.ToString(),
    };
}
