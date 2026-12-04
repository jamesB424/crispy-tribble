namespace EventTriage.App.Services;

/// <summary>Window/OS interactions, kept behind an interface so view models stay free of WPF types.</summary>
public interface IUiServices
{
    void ShowError(string title, string message);
    void Shutdown();
    void OpenWithShell(string path);

    /// <summary>Copies text to the clipboard. Returns false if the clipboard was busy.</summary>
    bool SetClipboardText(string text);

    /// <summary>Shows a Save As dialog. Returns the chosen path, or null if cancelled.</summary>
    string? PickSaveFile(string title, string filter, string defaultFileName);

    void ApplyTheme(bool dark);

    /// <summary>Opens the multi-PC scan window (not modal).</summary>
    void ShowFleet(EventTriage.App.ViewModels.FleetViewModel viewModel);
}
