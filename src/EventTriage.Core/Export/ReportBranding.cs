namespace EventTriage.Core.Export;

/// <summary>Your MSP's name and logo at the top of HTML reports. The logo is embedded, so the report stays one file.</summary>
public sealed record ReportBranding(string? CompanyName, string? LogoDataUri)
{
    public const int MaxLogoBytes = 1024 * 1024;

    public bool IsEmpty => string.IsNullOrWhiteSpace(CompanyName) && string.IsNullOrWhiteSpace(LogoDataUri);

    /// <summary>Reads a PNG, JPEG, GIF, BMP or SVG logo into a data: URI. A missing, huge or unknown file is skipped.</summary>
    public static ReportBranding From(string? companyName, string? logoPath)
    {
        string? uri = null;
        if (!string.IsNullOrWhiteSpace(logoPath) && File.Exists(logoPath))
        {
            var mime = Path.GetExtension(logoPath).ToLowerInvariant() switch
            {
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".gif" => "image/gif",
                ".bmp" => "image/bmp",
                ".svg" => "image/svg+xml",
                _ => null,
            };
            try
            {
                var info = new FileInfo(logoPath);
                if (mime is not null && info.Length <= MaxLogoBytes)
                    uri = $"data:{mime};base64,{Convert.ToBase64String(File.ReadAllBytes(logoPath))}";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return new ReportBranding(string.IsNullOrWhiteSpace(companyName) ? null : companyName.Trim(), uri);
    }

    /// <summary>The header block for an HTML report, or "" when there's nothing to show.</summary>
    public string HtmlHeader()
    {
        if (IsEmpty) return "";
        var name = System.Net.WebUtility.HtmlEncode(CompanyName ?? "");
        var logo = string.IsNullOrWhiteSpace(LogoDataUri) ? "" : $"<img src=\"{System.Net.WebUtility.HtmlEncode(LogoDataUri)}\" alt=\"{name}\">";
        return $"<div class=\"brand\">{logo}<span>{name}</span></div>";
    }

    public string FooterPrefix => string.IsNullOrWhiteSpace(CompanyName) ? "" : $"Prepared by {System.Net.WebUtility.HtmlEncode(CompanyName)}. ";

    public const string Css = ".brand { display:flex; align-items:center; gap:12px; padding-bottom:12px; margin-bottom:14px; border-bottom:1px solid #d8dce3; font-size:18px; font-weight:600; } .brand img { max-height:48px; max-width:220px; }";
}
