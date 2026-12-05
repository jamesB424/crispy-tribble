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
