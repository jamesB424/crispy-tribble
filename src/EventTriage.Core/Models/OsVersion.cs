namespace EventTriage.Core.Models;

public static class OsVersion
{
    /// <summary>
    /// Builds a friendly OS name from registry values. Windows 11 still reports "Windows 10" in ProductName,
    /// so builds 22000 and later are corrected.
    /// </summary>
    public static (string Description, string Build) Describe(string? productName, string? displayVersion, string? currentBuild, int? ubr)
    {
        var name = string.IsNullOrWhiteSpace(productName) ? "Windows" : productName.Trim();
        if (int.TryParse(currentBuild, out var build) && build >= 22000 && name.StartsWith("Windows 10", StringComparison.OrdinalIgnoreCase))
            name = "Windows 11" + name["Windows 10".Length..];

        if (!string.IsNullOrWhiteSpace(displayVersion)) name += " " + displayVersion.Trim();

        var buildText = string.IsNullOrWhiteSpace(currentBuild) ? "Unknown" : currentBuild.Trim();
        if (ubr is int u && buildText != "Unknown") buildText += "." + u;
        return (name, buildText);
    }
}
