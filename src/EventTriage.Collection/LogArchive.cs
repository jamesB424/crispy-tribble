using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO.Compression;

namespace EventTriage.Collection;

/// <summary>
/// "Save this PC's logs": the System, Application and Security logs for the scan window as .evtx files (with their
/// message text, so they open on another PC), plus any extra files such as the HTML report, in one zip.
/// </summary>
public static class LogArchive
{
    public static readonly string[] Logs = ["System", "Application", "Security"];

    /// <summary>XPath for events between two local times.</summary>
    public static string TimeQuery(DateTime start, DateTime end) =>
        $"*[System[TimeCreated[@SystemTime>='{start.ToUniversalTime():yyyy-MM-ddTHH:mm:ss.fffZ}' and @SystemTime<='{end.ToUniversalTime():yyyy-MM-ddTHH:mm:ss.fffZ}']]]";

    /// <summary>Writes the zip. Returns notes about logs that couldn't be saved (e.g. Security without admin rights).</summary>
    public static Task<IReadOnlyList<string>> SaveAsync(string zipPath, DateTime start, DateTime end,
        IReadOnlyList<(string Name, string Content)> extras, CancellationToken ct) => Task.Run(() =>
    {
        var notes = new List<string>();
        var dir = Path.Combine(Path.GetTempPath(), "EventTriage-logs-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var query = TimeQuery(start, end);
            foreach (var log in Logs)
            {
                ct.ThrowIfCancellationRequested();
                var target = Path.Combine(dir, log + ".evtx");
                try
                {
                    using var session = new EventLogSession();
                    session.ExportLogAndMessages(log, PathType.LogName, query, target, false, CultureInfo.CurrentCulture);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or EventLogException)
                {
                    // The .evtx may exist even if adding the message files failed; keep it if so.
                    if (!File.Exists(target))
                        notes.Add(ex is UnauthorizedAccessException || ex.Message.Contains("denied", StringComparison.OrdinalIgnoreCase)
                            ? $"{log} log skipped (needs administrator rights)"
                            : $"{log} log skipped ({ex.Message.Trim()})");
                }
            }
            foreach (var (name, content) in extras)
                File.WriteAllText(Path.Combine(dir, name), content, new System.Text.UTF8Encoding(false));
            if (notes.Count > 0)
                File.WriteAllLines(Path.Combine(dir, "notes.txt"), notes);

            ct.ThrowIfCancellationRequested();
            if (File.Exists(zipPath)) File.Delete(zipPath);
            ZipFile.CreateFromDirectory(dir, zipPath, CompressionLevel.Optimal, includeBaseDirectory: false);
            return (IReadOnlyList<string>)notes;
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }, ct);
}
