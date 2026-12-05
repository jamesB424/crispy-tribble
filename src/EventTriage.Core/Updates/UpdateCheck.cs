using System.Text.Json;

namespace EventTriage.Core.Updates;

/// <summary>The newest release on GitHub, from the "latest release" API.</summary>
public sealed record ReleaseInfo(Version Version, string Tag, string Url);

/// <summary>
/// Compares this build with the newest GitHub release. Only runs when the user clicks "Check for updates":
/// the privacy policy promises no automatic network traffic.
/// </summary>
public static class UpdateCheck
{
    public const string LatestReleaseApi = "https://api.github.com/repos/jamesB424/crispy-tribble/releases/latest";
    public const string ReleasesPage = "https://github.com/jamesB424/crispy-tribble/releases/latest";

    /// <summary>"v1.6.0", "1.6", "EventTriage 1.6.0" all give 1.6.0. Null if there's no version in it.</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(text, @"(\d+)\.(\d+)(?:\.(\d+))?");
        if (!m.Success) return null;
        return new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
    }

    /// <summary>Reads tag_name and html_url from the API response. Null if it isn't a usable release.</summary>
    public static ReleaseInfo? ParseLatest(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (root.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) return null;
            if (root.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True) return null;
            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            var url = root.TryGetProperty("html_url", out var u) ? u.GetString() : null;
            var version = ParseVersion(tag);
            return version is null ? null : new ReleaseInfo(version, tag!, string.IsNullOrWhiteSpace(url) ? ReleasesPage : url!);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Compares major.minor.build only (a 4th part from the build system is ignored).</summary>
    public static bool IsNewer(Version latest, Version current) =>
        new Version(latest.Major, latest.Minor, Math.Max(latest.Build, 0)) > new Version(current.Major, current.Minor, Math.Max(current.Build, 0));

    /// <summary>The sentence shown after a check.</summary>
    public static string Describe(ReleaseInfo? latest, Version current) =>
        latest is null ? "Couldn't read the latest release from GitHub."
        : IsNewer(latest.Version, current) ? $"EventTriage {latest.Version.ToString(3)} is available (you have {current.ToString(3)})."
        : $"You have the latest version ({current.ToString(3)}).";
}
