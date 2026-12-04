using System.Text;
using System.Text.RegularExpressions;

namespace EventTriage.Core.Rules;

/// <summary>
/// Fills a rule's "details" template from event data.
/// {Name} inserts a named data item, {#0} the first data item by position,
/// and {Name|logonType} or {Name|win32} applies a formatter. Missing values become "-";
/// if every placeholder is missing the result is null.
/// </summary>
public static partial class DetailTemplate
{
    [GeneratedRegex(@"\{(?<key>#?\w+)(\|(?<fmt>\w+))?\}")]
    private static partial Regex Placeholder();

    public static string? Render(string? template, EventData data)
    {
        if (string.IsNullOrWhiteSpace(template)) return null;
        var found = 0;
        var total = 0;
        var result = Placeholder().Replace(template, m =>
        {
            var key = m.Groups["key"].Value;
            string? value;
            if (key.StartsWith('#'))
            {
                value = int.TryParse(key.AsSpan(1), out var index) && index >= 0 && index < data.Ordered.Count
                    ? data.Ordered[index]
                    : null;
            }
            else
            {
                value = data.Get(key);
            }

            if (m.Groups["fmt"].Success) value = ApplyFormat(m.Groups["fmt"].Value, value);
            total++;
            if (string.IsNullOrWhiteSpace(value)) return "-";
            found++;
            return value;
        });

        // If the event had none of the fields the template asks for, show nothing rather than "-: -".
        return total > 0 && found == 0 ? null : result;
    }

    private static string? ApplyFormat(string format, string? value) => format.ToLowerInvariant() switch
    {
        "logontype" => LogonTypeName(value),
        "win32" => Win32Error(value),
        "upper" => value?.ToUpperInvariant(),
        "lower" => value?.ToLowerInvariant(),
        _ => value,
    };

    /// <summary>
    /// Service Control Manager stores error codes as insertion strings like "%%1053".
    /// Turns that into "error 1053: The service did not respond..." (the text comes from Windows).
    /// </summary>
    public static string? Win32Error(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return value;
        var raw = value.Trim();
        var digits = raw.StartsWith("%%", StringComparison.Ordinal) ? raw[2..] : raw;
        if (!int.TryParse(digits, out var code)) return value;
        var text = OperatingSystem.IsWindows() ? new System.ComponentModel.Win32Exception(code).Message : null;
        return string.IsNullOrWhiteSpace(text) || text.StartsWith("Unknown error", StringComparison.OrdinalIgnoreCase)
            ? $"error {code}"
            : $"error {code}: {text.TrimEnd('.', ' ', '\r', '\n')}";
    }

    /// <summary>Turns a numeric logon type into "3 (Network)".</summary>
    public static string? LogonTypeName(string? value)
    {
        if (!int.TryParse(value, out var t)) return value;
        var name = t switch
        {
            2 => "Interactive",
            3 => "Network",
            4 => "Batch",
            5 => "Service",
            7 => "Unlock",
            8 => "NetworkCleartext",
            9 => "NewCredentials",
            10 => "RemoteInteractive/RDP",
            11 => "CachedInteractive",
            12 => "CachedRemoteInteractive",
            13 => "CachedUnlock",
            _ => null,
        };
        return name is null ? value : $"{t} ({name})";
    }
}
