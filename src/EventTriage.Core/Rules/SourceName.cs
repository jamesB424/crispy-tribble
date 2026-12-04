namespace EventTriage.Core.Rules;

/// <summary>
/// Normalises event source/provider names so rules can be written the way techs say them.
/// "Kernel-Power", "Microsoft-Windows-Kernel-Power" and "kernel power" all match each other,
/// as do "DNS Client" and "Microsoft-Windows-DNS-Client".
/// </summary>
public static class SourceName
{
    private const string MsPrefix = "microsoft-windows-";

    public static string Normalize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var s = name.Trim().ToLowerInvariant();
        if (s.StartsWith(MsPrefix, StringComparison.Ordinal)) s = s[MsPrefix.Length..];
        Span<char> buffer = stackalloc char[s.Length];
        var n = 0;
        foreach (var c in s)
        {
            if (char.IsLetterOrDigit(c)) buffer[n++] = c;
        }
        return new string(buffer[..n]);
    }
}
