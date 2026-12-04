using System.Diagnostics;
using System.Windows;

namespace EventTriage.App.Services;

public sealed class UiServices : IUiServices
{
    public void ShowError(string title, string message) =>
        MessageBox.Show(Application.Current.MainWindow!, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);

    public void Shutdown() => Application.Current.Shutdown();

    public bool SetClipboardText(string text)
    {
        // Another app can hold the clipboard open briefly (CLIPBRD_E_CANT_OPEN); retry a few times.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(text, copy: true);
                return true;
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                Thread.Sleep(50);
            }
        }
        return false;
    }

    public void OpenWithShell(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ShowError("EventTriage", $"Could not open {path}: {ex.Message}");
        }
    }
}
