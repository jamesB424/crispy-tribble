using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Collection;

public sealed record CollectionRequest
{
    public required TimeWindow Window { get; init; }
    public required RuleEngine Engine { get; init; }

    /// <summary>Null or empty means the local machine.</summary>
    public string? ComputerName { get; init; }

    /// <summary>Whether to read the Security log. Locally this requires elevation.</summary>
    public bool IncludeSecurity { get; init; }

    /// <summary>Why Security was skipped, shown in the banner and ticket summary.</summary>
    public string? SecuritySkipReason { get; init; }

    /// <summary>Safety cap per log so a noisy machine can't exhaust memory. Newest events are kept.</summary>
    public int MaxEventsPerLog { get; init; } = 20_000;

    /// <summary>
    /// Saved event log files (.evtx) to read instead of the live logs. When set, <see cref="ComputerName"/> and
    /// <see cref="Window"/> are ignored: every Critical/Error and rule event in the files is read.
    /// </summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    public bool IsFromFiles => Files.Count > 0;

    public bool IsRemote => !IsFromFiles && IsRemoteName(ComputerName);

    /// <summary>Blank, ".", "localhost" and this machine's own name all mean the local computer.</summary>
    public static bool IsRemoteName(string? computerName)
    {
        if (string.IsNullOrWhiteSpace(computerName)) return false;
        var name = computerName.Trim();
        return name != "." &&
               !string.Equals(name, "localhost", StringComparison.OrdinalIgnoreCase) &&
               !string.Equals(name, Environment.MachineName, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record CollectionProgress(string Message, int EventsRead, double Percent);

public sealed record CollectionResult(IReadOnlyList<TriageEvent> Events, IReadOnlyList<LogCollectionStatus> LogStatuses);

/// <summary>Thrown when a remote computer can't be reached or refuses access.</summary>
public sealed class RemoteConnectionException(string message, Exception? inner = null) : Exception(message, inner);

public interface IEventCollector
{
    Task<CollectionResult> CollectAsync(CollectionRequest request, IProgress<CollectionProgress>? progress, CancellationToken cancellationToken);
}
