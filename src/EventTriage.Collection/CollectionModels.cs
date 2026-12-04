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

    public bool IsRemote => !string.IsNullOrWhiteSpace(ComputerName) &&
        !string.Equals(ComputerName.Trim(), Environment.MachineName, StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(ComputerName.Trim(), "localhost", StringComparison.OrdinalIgnoreCase) &&
        ComputerName.Trim() != ".";
}

public sealed record CollectionProgress(string Message, int EventsRead, double Percent);

public sealed record CollectionResult(IReadOnlyList<TriageEvent> Events, IReadOnlyList<LogCollectionStatus> LogStatuses);

/// <summary>Thrown when a remote computer can't be reached or refuses access.</summary>
public sealed class RemoteConnectionException(string message, Exception? inner = null) : Exception(message, inner);

public interface IEventCollector
{
    Task<CollectionResult> CollectAsync(CollectionRequest request, IProgress<CollectionProgress>? progress, CancellationToken cancellationToken);
}
