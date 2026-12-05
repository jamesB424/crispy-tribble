using System.ComponentModel;
using System.Diagnostics.Eventing.Reader;
using System.Text;
using EventTriage.Core.Models;
using EventTriage.Core.Queries;
using EventTriage.Core.Rules;

namespace EventTriage.Collection;

/// <summary>Reads Critical/Error and rule-targeted events with EventLogReader and structured XPath queries.</summary>
public sealed class EventLogCollector : IEventCollector
{
    public static readonly string[] Logs = ["System", "Application", "Security"];

    /// <summary>
    /// The base logs plus any other log a rule names (e.g. WLAN-AutoConfig/Operational for Wi-Fi drops,
    /// Diagnostics-Performance/Operational for slow boots). Extra logs are read for rule IDs only.
    /// </summary>
    public static IReadOnlyList<string> LogsFor(RuleEngine engine) =>
        [.. Logs, .. engine.RuleSet.Rules.Select(r => r.Log).Where(l => !string.IsNullOrWhiteSpace(l))
            .Select(l => l!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(l => !Logs.Contains(l, StringComparer.OrdinalIgnoreCase))];

    private static bool IsExtraLog(string log) => !Logs.Contains(log, StringComparer.OrdinalIgnoreCase);
    private static readonly int[] ErrorLevels = [1, 2];
    private const int MaxConsecutiveReadFailures = 50;

    public Task<CollectionResult> CollectAsync(CollectionRequest request, IProgress<CollectionProgress>? progress, CancellationToken cancellationToken) =>
        // EventLogReader is synchronous; keep it off the UI thread.
        Task.Run(() => Collect(request, progress, cancellationToken), cancellationToken);

    private static CollectionResult Collect(CollectionRequest request, IProgress<CollectionProgress>? progress, CancellationToken ct)
    {
        if (request.IsFromFiles) return CollectFiles(request, progress, ct);

        using var session = request.IsRemote ? new EventLogSession(request.ComputerName!.Trim()) : new EventLogSession();
        if (request.IsRemote)
        {
            progress?.Report(new CollectionProgress($"Connecting to {request.ComputerName}...", 0, 0));
            VerifyRemote(session, request.ComputerName!.Trim());
        }

        var events = new List<TriageEvent>();
        var statuses = new List<LogCollectionStatus>();

        var logs = LogsFor(request.Engine);
        for (var i = 0; i < logs.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var log = logs[i];
            var basePercent = 100.0 * i / logs.Count;

            int[]? levels;
            IReadOnlyList<int> ids;
            if (log == "Security")
            {
                if (!request.IncludeSecurity)
                {
                    statuses.Add(new LogCollectionStatus(log, LogOutcome.Skipped, 0, request.SecuritySkipReason ?? "not running as administrator"));
                    continue;
                }
                levels = null; // Security events are Audit Failure/Success, not Error; use rule IDs only.
                ids = request.Engine.EventIdsForLog(log);
                if (ids.Count == 0)
                {
                    statuses.Add(new LogCollectionStatus(log, LogOutcome.Skipped, 0, "no rules target the Security log"));
                    continue;
                }
            }
            else if (IsExtraLog(log))
            {
                levels = null; // operational logs are chatty; only the events rules ask for
                ids = request.Engine.EventIdsForLog(log);
            }
            else
            {
                levels = ErrorLevels;
                // Include rule IDs at any level, e.g. WHEA 19 and DNS 1014 are logged as Warnings.
                ids = request.Engine.EventIdsForLog(log)
                    .Concat(request.Engine.RuleSet.Rules.Where(r => string.IsNullOrWhiteSpace(r.Log)).SelectMany(r => r.EventIds))
                    .Distinct().ToList();
            }

            progress?.Report(new CollectionProgress($"Reading {log} log...", events.Count, basePercent));
            var status = ReadLog(session, log, request, levels, ids, events, progress, basePercent, ct);
            // A missing optional log (no Wi-Fi log on a server) isn't worth a note.
            if (IsExtraLog(log) && status.Outcome == LogOutcome.NotFound) continue;
            statuses.Add(status);
        }

        progress?.Report(new CollectionProgress($"Read {events.Count:N0} events.", events.Count, 100));
        return new CollectionResult(events, statuses);
    }

    /// <summary>
    /// Reads saved .evtx files: Critical/Error events, every rule's event IDs (the file may hold any log) and the
    /// timeline markers, with no time limit. Newest events first, capped per file like a live log.
    /// </summary>
    private static CollectionResult CollectFiles(CollectionRequest request, IProgress<CollectionProgress>? progress, CancellationToken ct)
    {
        using var session = new EventLogSession();
        var events = new List<TriageEvent>();
        var statuses = new List<LogCollectionStatus>();
        var ids = request.Engine.RuleSet.Rules.SelectMany(r => r.EventIds).Distinct().ToList();
        for (var i = 0; i < request.Files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var path = Path.GetFullPath(request.Files[i]);
            var name = Path.GetFileName(path);
            var basePercent = 100.0 * i / request.Files.Count;
            if (!File.Exists(path))
            {
                statuses.Add(new LogCollectionStatus(name, LogOutcome.NotFound, 0, "file not found"));
                continue;
            }
            progress?.Report(new CollectionProgress($"Reading {name}...", events.Count, basePercent));
            statuses.Add(ReadLog(session, "file://" + path, request, ErrorLevels, ids, events, progress, basePercent, ct,
                displayName: name, pathType: PathType.FilePath, timeline: true));
        }
        progress?.Report(new CollectionProgress($"Read {events.Count:N0} events.", events.Count, 100));
        return new CollectionResult(events, statuses);
    }

    private static LogCollectionStatus ReadLog(
        EventLogSession session, string log, CollectionRequest request, int[]? levels, IReadOnlyList<int> ids,
        List<TriageEvent> sink, IProgress<CollectionProgress>? progress, double basePercent, CancellationToken ct,
        string? displayName = null, PathType pathType = PathType.LogName, bool timeline = false)
    {
        var fromFile = pathType == PathType.FilePath;
        var shownName = displayName ?? log;
        var count = 0;
        var malformed = 0;
        var truncated = false;
        try
        {
            // Boots, shutdowns, installed updates, drivers and services are Information events: ask for them by provider.
            var markers = timeline || log.Equals("System", StringComparison.OrdinalIgnoreCase) ? EventTriage.Core.Analysis.TimelineMarkers.SystemConditions : null;
            var xml = EventQueryBuilder.BuildStructuredQuery(log, fromFile ? null : request.Window.Duration, request.Window.EndOffset, levels, ids, markers);
            // Path is ignored for structured queries (they name the log), but passing it keeps errors readable.
            var query = new EventLogQuery(fromFile ? log["file://".Length..] : log, pathType, xml)
            {
                Session = session,
                ReverseDirection = true, // newest first, so the cap keeps the most recent events
                TolerateQueryErrors = true,
            };

            using var reader = new EventLogReader(query);
            var consecutiveFailures = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                EventRecord? record;
                try
                {
                    record = reader.ReadEvent();
                    consecutiveFailures = 0;
                }
                catch (EventLogException) when (++consecutiveFailures < MaxConsecutiveReadFailures)
                {
                    malformed++;
                    continue;
                }

                if (record is null) break;
                using (record)
                {
                    var e = Convert(record, fromFile ? "" : log, request.ComputerName);
                    if (e is null) { malformed++; continue; }
                    sink.Add(e);
                    count++;
                }

                if (count % 250 == 0)
                    progress?.Report(new CollectionProgress($"Reading {shownName}{(fromFile ? "" : " log")} ({count:N0} events)...", sink.Count, basePercent));

                if (count >= request.MaxEventsPerLog)
                {
                    truncated = true;
                    break;
                }
            }

            var note = new List<string>();
            if (truncated) note.Add($"stopped at {request.MaxEventsPerLog:N0} events, newest kept");
            if (malformed > 0) note.Add($"{malformed} unreadable event(s) skipped");
            return new LogCollectionStatus(shownName, LogOutcome.Success, count, note.Count > 0 ? string.Join("; ", note) : null)
            {
                MalformedCount = malformed,
                Truncated = truncated,
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (EventLogNotFoundException ex)
        {
            return new LogCollectionStatus(shownName, LogOutcome.NotFound, count, ex.Message);
        }
        catch (UnauthorizedAccessException)
        {
            var msg = log == "Security"
                ? "access denied; reading the Security log needs administrator rights"
                : "access denied";
            return new LogCollectionStatus(shownName, LogOutcome.AccessDenied, count, msg);
        }
        catch (EventLogException ex)
        {
            return new LogCollectionStatus(shownName, LogOutcome.Failed, count, ex.Message);
        }
    }

    /// <summary>Converts one record. Returns null only if the record is unusable.</summary>
    internal static TriageEvent? Convert(EventRecord record, string log, string? computerName)
    {
        try
        {
            var provider = Safe(() => record.ProviderName) ?? "Unknown";
            var xml = Safe(() => record.ToXml()) ?? "";
            var level = Safe(() => (int?)record.Level);
            var keywords = Safe(() => record.Keywords);
            var message = Safe(() => record.FormatDescription());

            if (string.IsNullOrWhiteSpace(message))
                message = FallbackMessage(record, provider);

            return new TriageEvent
            {
                LogName = Safe(() => record.LogName) ?? log,
                ProviderName = provider,
                EventSourceName = EventXml.GetEventSourceName(xml),
                EventId = record.Id,
                Level = EventLevelKindExtensions.FromRaw(level, keywords),
                TimeCreated = Safe(() => record.TimeCreated) ?? DateTime.MinValue,
                MachineName = Safe(() => record.MachineName) ?? computerName ?? Environment.MachineName,
                RecordId = Safe(() => record.RecordId),
                Message = TextCleanup.StripBidiMarks(message),
                Xml = xml,
            };
        }
        catch (Exception ex) when (ex is EventLogException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    /// <summary>Like Event Viewer's "description could not be found" text, plus the raw data so nothing is lost.</summary>
    private static string FallbackMessage(EventRecord record, string provider)
    {
        var sb = new StringBuilder();
        sb.Append($"The description for event ID {record.Id} from source {provider} could not be found ");
        sb.Append("(the provider's message file may be missing on this computer).");
        var props = Safe(() => record.Properties);
        if (props is { Count: > 0 })
        {
            sb.AppendLine().AppendLine().AppendLine("Event data:");
            foreach (var p in props)
                sb.AppendLine("  " + (p.Value?.ToString() ?? ""));
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>Message DLLs and malformed records throw from individual properties; treat that as "unknown".</summary>
    private static T? Safe<T>(Func<T?> get)
    {
        try { return get(); }
        catch (Exception ex) when (ex is EventLogException or InvalidOperationException or Win32Exception or UnauthorizedAccessException)
        {
            return default;
        }
    }

    private static void VerifyRemote(EventLogSession session, string computer)
    {
        try
        {
            _ = session.GetLogInformation("System", PathType.LogName);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new RemoteConnectionException(
                $"Access denied on {computer}. Your account needs to be a local administrator there (or in the Event Log Readers group).", ex);
        }
        catch (EventLogException ex)
        {
            throw new RemoteConnectionException(
                $"Could not connect to {computer}: {ex.Message.Trim()} Check that the computer is on and the name is right, " +
                "and that the firewall allows the \"Remote Event Log Management\" rules.", ex);
        }
    }
}
