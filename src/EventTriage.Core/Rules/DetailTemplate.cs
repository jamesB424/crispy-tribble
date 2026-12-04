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
        "bugcheck" => BugcheckCode(value),
        "livekernel" => LiveKernelCode(value),
        "upper" => value?.ToUpperInvariant(),
        "lower" => value?.ToLowerInvariant(),
        _ => value,
    };

    /// <summary>WER LiveKernelEvent codes are hex without a prefix ("141", "1a8"): "141 (VIDEO_ENGINE_TIMEOUT_DETECTED)".</summary>
    public static string? LiveKernelCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return value;
        var v = value.Trim();
        var digits = v.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? v[2..] : v;
        if (!uint.TryParse(digits, System.Globalization.NumberStyles.HexNumber, null, out var code)) return v;
        var stop = EventTriage.Core.Crashes.StopCodes.Lookup(code);
        return stop.Name == "UNKNOWN_STOP_CODE" ? v : $"{v} ({stop.Name})";
    }

    /// <summary>
    /// Service Control Manager stores error codes as insertion strings like "%%1053" or, for HRESULTs,
    /// "%%2147943515" (0x8007045B). Win32 errors wrapped in an HRESULT (facility 7) are unwrapped, so both
    /// read as "error 1115: A system shutdown is in progress". Other HRESULTs show in hex. The text comes from Windows.
    /// </summary>
    public static string? Win32Error(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return value;
        var raw = value.Trim();
        var digits = raw.StartsWith("%%", StringComparison.Ordinal) ? raw[2..] : raw;
        uint code;
        if (digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (!uint.TryParse(digits.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out code)) return value;
        }
        else if (!uint.TryParse(digits, out code))
        {
            // Negative values are HRESULTs printed as signed ints.
            if (!int.TryParse(digits, out var signed)) return value;
            code = unchecked((uint)signed);
        }

        string label;
        int lookup;
        if ((code & 0xFFFF0000) == 0x80070000)
        {
            lookup = (int)(code & 0xFFFF); // HRESULT_FROM_WIN32
            label = $"error {lookup}";
        }
        else if (code > 0xFFFF)
        {
            lookup = unchecked((int)code);
            label = $"error 0x{code:X8}";
        }
        else
        {
            lookup = (int)code;
            label = $"error {lookup}";
        }

        var text = OperatingSystem.IsWindows() ? new System.ComponentModel.Win32Exception(lookup).Message : null;
        return string.IsNullOrWhiteSpace(text) || text.StartsWith("Unknown error", StringComparison.OrdinalIgnoreCase)
            ? label
            : $"{label}: {text.Trim().TrimEnd('.')}";
    }

    /// <summary>
    /// Kernel-Power 41 logs BugcheckCode in decimal. 0 means there was no blue screen (power loss,
    /// a held power button or a hard hang); anything else is shown as the familiar hex stop code.
    /// </summary>
    public static string? BugcheckCode(string? value)
    {
        if (!ulong.TryParse(value?.Trim(), out var code)) return value;
        return code == 0 ? "0 (no blue screen: power loss, hard reset or hang)" : $"0x{code:X8}";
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
