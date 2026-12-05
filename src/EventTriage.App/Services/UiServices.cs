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

    public string? PickSaveFile(string title, string filter, string defaultFileName)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = title,
            Filter = filter,
            FileName = defaultFileName,
            AddExtension = true,
            OverwritePrompt = true,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };
        return dialog.ShowDialog(Application.Current.MainWindow) == true ? dialog.FileName : null;
    }

    public void ApplyTheme(bool dark, bool highContrast = false) => ThemeManager.Apply(dark, highContrast);

    public EventTriage.App.ViewModels.FlagRuleViewModel? AskFlagRule(EventTriage.App.ViewModels.FlagRuleViewModel proposal)
    {
        var window = new FlagRuleWindow { DataContext = proposal, Owner = Application.Current.MainWindow };
        return window.ShowDialog() == true ? proposal : null;
    }

    public bool ShowSettings(EventTriage.App.ViewModels.SettingsViewModel viewModel) =>
        new SettingsWindow { DataContext = viewModel, Owner = Application.Current.MainWindow }.ShowDialog() == true;

    public string? PickOpenFile(string title, string filter)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        return dialog.ShowDialog(Application.Current.MainWindow) == true ? dialog.FileName : null;
    }

    public void ShowFleet(EventTriage.App.ViewModels.FleetViewModel viewModel) =>
        new FleetWindow { DataContext = viewModel, Owner = Application.Current.MainWindow }.Show();

    public void ShowCompare(EventTriage.App.ViewModels.CompareViewModel viewModel) =>
        new CompareWindow { DataContext = viewModel, Owner = Application.Current.MainWindow }.Show();

    public IReadOnlyList<string>? PickOpenFiles(string title, string filter)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = filter, Multiselect = true, CheckFileExists = true };
        return dialog.ShowDialog(Application.Current.MainWindow) == true ? dialog.FileNames : null;
    }

    public bool Confirm(string title, string message) =>
        MessageBox.Show(Application.Current.MainWindow!, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    public string? Launch(string file, string? arguments, bool elevate)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = true };
            if (!string.IsNullOrEmpty(arguments)) psi.Arguments = arguments;
            if (elevate) psi.Verb = "runas";
            Process.Start(psi);
            return null;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return "Cancelled.";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return ex.Message;
        }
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
