namespace EventTriage.Core.Crashes;

/// <summary>Picks the "something changed" records out of Reliability Monitor and shortens them.</summary>
public static class ReliabilityParser
{
    /// <summary>Source/event pairs that mean software or a driver was installed, updated or removed.</summary>
    private static readonly Dictionary<(string Source, int Id), string> ChangeKinds = new()
    {
        [("MsiInstaller", 11707)] = "Installed",
        [("MsiInstaller", 11708)] = "Install failed",
        [("MsiInstaller", 11724)] = "Removed",
        [("Microsoft-Windows-WindowsUpdateClient", 19)] = "Update installed",
        [("Microsoft-Windows-WindowsUpdateClient", 20)] = "Update failed",
        [("Microsoft-Windows-UserPnp", 20001)] = "Driver installed",
        [("Microsoft-Windows-UserPnp", 20003)] = "Driver service added",
    };

    public static string? ChangeKind(string? source, int eventId) =>
        source is not null && ChangeKinds.TryGetValue((source, eventId), out var kind) ? kind : null;

    /// <summary>Wql filter for the change sources, to keep the query small.</summary>
    public static string SourceFilter =>
        string.Join(" OR ", ChangeKinds.Keys.Select(k => k.Source).Distinct().Select(s => $"SourceName = '{s}'"));

    /// <summary>Null if the record isn't a change. Product falls back to a name pulled from the message.</summary>
    public static ReliabilityChange? ToChange(DateTime time, string? source, int eventId, string? product, string? message)
    {
        var kind = ChangeKind(source, eventId);
        if (kind is null) return null;
        var text = Shorten(message);
        if (string.IsNullOrWhiteSpace(product) || (text is not null && text.Contains(product.Trim(), StringComparison.OrdinalIgnoreCase) && Extract(text) is not null))
        {
            // Windows Update: the product name is the message's subject, so don't repeat it.
            var extracted = Extract(text);
            if (extracted is not null) return new ReliabilityChange(time, extracted, source!, kind);
        }
        var name = string.IsNullOrWhiteSpace(product) ? source! : product!.Trim();
        return new ReliabilityChange(time, name, source!, kind + (text is null ? "" : $": {text}"));
    }

    /// <summary>First line, at most 200 characters.</summary>
    public static string? Shorten(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return null;
        var line = message.Trim().Split('\n')[0].Trim();
        return line.Length <= 200 ? line : line[..197] + "...";
    }

    /// <summary>"Installation Successful: Windows successfully installed the following update: KB5030211 ..." -> the update name.</summary>
    private static string? Extract(string? text)
    {
        if (text is null) return null;
        var i = text.IndexOf("update: ", StringComparison.OrdinalIgnoreCase);
        return i >= 0 ? text[(i + 8)..].Trim().TrimEnd('.') : null;
    }
}
