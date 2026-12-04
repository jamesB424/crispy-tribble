using System.Text;
using System.Text.RegularExpressions;

namespace EventTriage.Core.Rules;

/// <summary>
/// Fills a rule's "details" template from event data.
/// {Name} inserts a named data item, {#0} the first data item by position,
/// and {Name|logonType} or {Name|win32} applies a formatter. {msg:Label} takes the value after "Label:"
/// in the rendered message (WHEA and Diagnostics-Performance print their details that way), and a named
/// item missing from EventData falls back to the message label with the same words ("FriendlyName" finds
/// "Friendly Name : ..."). Missing values become "-"; if every placeholder is missing the result is null.
/// </summary>
public static partial class DetailTemplate
{
    [GeneratedRegex(@"\{(?<key>#?\w+|msg:[^}|]+)(\|(?<fmt>\w+))?\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"(?<=[a-z])(?=[A-Z])")]
    private static partial Regex CamelBoundary();

    public static string? Render(string? template, EventData data, string? message = null)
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
            else if (key.StartsWith("msg:", StringComparison.OrdinalIgnoreCase))
            {
                value = MessageValue(message, key[4..]);
            }
            else
            {
                value = Field(data, message, key);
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

    /// <summary>A named EventData item, or the message line labelled with the same words ("FriendlyName" finds "Friendly Name : ...").</summary>
    public static string? Field(EventData data, string? message, string key)
    {
        var value = data.Get(key);
        return string.IsNullOrWhiteSpace(value) ? MessageValue(message, CamelBoundary().Replace(key, " ")) : value;
    }

    /// <summary>
    /// The value on the first message line whose label ends with <paramref name="label"/>, e.g. "Error Type"
    /// finds "Error Type: Cache Hierarchy Error" and "Component" finds "Reported by component: Processor Core".
    /// </summary>
    public static string? MessageValue(string? message, string label)
    {
        if (string.IsNullOrWhiteSpace(message) || string.IsNullOrWhiteSpace(label)) return null;
        label = label.Trim();
        foreach (var raw in message.Split('\n'))
        {
            var line = raw.Trim();
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var name = line[..colon].Trim();
            if (!name.EndsWith(label, StringComparison.OrdinalIgnoreCase)) continue;
            if (name.Length > label.Length && char.IsLetterOrDigit(name[name.Length - label.Length - 1])) continue;
            var value = line[(colon + 1)..].Trim();
            return value.Length == 0 ? null : value;
        }
        return null;
    }

    private static string? ApplyFormat(string format, string? value) => format.ToLowerInvariant() switch
    {
        "pcidevice" => PciDevice(value),
        "ms" => Milliseconds(value),
        "logontype" => LogonTypeName(value),
        "win32" => Win32Error(value),
        "bugcheck" => BugcheckCode(value),
        "livekernel" => LiveKernelCode(value),
        "upper" => value?.ToUpperInvariant(),
        "lower" => value?.ToLowerInvariant(),
        _ => value,
    };

    private static readonly Dictionary<string, string> PciVendors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["8086"] = "Intel", ["1022"] = "AMD", ["1002"] = "AMD/ATI graphics", ["10DE"] = "NVIDIA",
        ["10EC"] = "Realtek", ["14E4"] = "Broadcom", ["168C"] = "Qualcomm Atheros", ["17CB"] = "Qualcomm",
        ["144D"] = "Samsung", ["15B7"] = "SanDisk/WD", ["1987"] = "Phison", ["1C5C"] = "SK hynix",
        ["126F"] = "Silicon Motion", ["1E0F"] = "Kioxia", ["1179"] = "Toshiba", ["1B4B"] = "Marvell",
        ["1B21"] = "ASMedia", ["1912"] = "Renesas USB", ["1D6A"] = "Aquantia", ["2646"] = "Kingston",
        ["1CC1"] = "ADATA", ["c0a9"] = "Micron/Crucial", ["1344"] = "Micron/Crucial", ["1E4B"] = "MAXIO",
        ["14C3"] = "MediaTek", ["8087"] = "Intel",
    };

    /// <summary>"PCI\VEN_10EC&amp;DEV_C822&amp;..." becomes "Realtek device 10EC:C822 (PCI\VEN_10EC&amp;DEV_C822...)".</summary>
    public static string? PciDevice(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return value;
        var m = Regex.Match(value, @"VEN_(?<v>[0-9A-F]{4})&DEV_(?<d>[0-9A-F]{4})", RegexOptions.IgnoreCase);
        if (!m.Success) return value.Trim();
        var vendor = PciVendors.TryGetValue(m.Groups["v"].Value, out var name) ? name : "Unknown vendor";
        return $"{vendor} device {m.Groups["v"].Value.ToUpperInvariant()}:{m.Groups["d"].Value.ToUpperInvariant()}";
    }

    /// <summary>"93412" or "93412ms" becomes "93.4 s"; small values stay in ms.</summary>
    public static string? Milliseconds(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return value;
        var digits = value.Trim();
        if (digits.EndsWith("ms", StringComparison.OrdinalIgnoreCase)) digits = digits[..^2].Trim();
        if (!long.TryParse(digits, out var ms)) return value.Trim();
        return ms < 1000 ? $"{ms} ms" : (ms / 1000.0).ToString(ms < 100_000 ? "0.0" : "0", System.Globalization.CultureInfo.InvariantCulture) + " s";
    }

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
