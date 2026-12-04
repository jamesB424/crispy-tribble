namespace EventTriage.App.Services;

/// <summary>Window/OS interactions, kept behind an interface so view models stay free of WPF types.</summary>
public interface IUiServices
{
    void ShowError(string title, string message);
    void Shutdown();
    void OpenWithShell(string path);

    /// <summary>Copies text to the clipboard. Returns false if the clipboard was busy.</summary>
    bool SetClipboardText(string text);
}
