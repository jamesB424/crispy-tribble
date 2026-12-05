using System.IO;
using System.Text.Json;

namespace EventTriage.App.Services;

/// <summary>Small per-user settings file in %LOCALAPPDATA%\EventTriage\settings.json.</summary>
public sealed class UserSettings
{
    /// <summary>Null until the user picks; the app then follows the Windows app theme.</summary>
    public bool? DarkMode { get; set; }

    /// <summary>Remote computers scanned before, newest first (at most 10).</summary>
    public List<string>? RecentComputers { get; set; }

    /// <summary>Your company name and logo on HTML reports.</summary>
    public string? CompanyName { get; set; }
    public string? LogoPath { get; set; }

    /// <summary>Text size, 80 to 200 (percent).</summary>
    public int? ZoomPercent { get; set; }

    /// <summary>High-contrast colours even when Windows contrast themes are off.</summary>
    public bool? HighContrast { get; set; }

    /// <summary>"Plain", "Markdown" or "Short": what Copy for ticket produces.</summary>
    public string? TicketFormat { get; set; }

    /// <summary>Where the main window was, so it opens in the same place.</summary>
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }

    /// <summary>Last tab and time window, restored on the next start.</summary>
    public int? LastTab { get; set; }
    public string? LastWindow { get; set; }

    /// <summary>Saved computer lists for the Several PCs window, by name.</summary>
    public Dictionary<string, List<string>>? FleetLists { get; set; }

    private static string FilePath => Path.Combine(AppPaths.SettingsDirectory, "settings.json");

    public static UserSettings Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(FilePath)) ?? new UserSettings()
                : new UserSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new UserSettings(); // a broken settings file should never stop the app
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.SettingsDirectory);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
