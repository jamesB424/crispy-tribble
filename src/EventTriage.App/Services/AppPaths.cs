using System.IO;

namespace EventTriage.App.Services;

public static class AppPaths
{
    /// <summary>rules.json next to EventTriage.exe (works for single-file publish too).</summary>
    public static string RulesFile => Path.Combine(AppContext.BaseDirectory, "rules.json");

    /// <summary>%LOCALAPPDATA%\EventTriage for per-user settings.</summary>
    public static string SettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EventTriage");
}
