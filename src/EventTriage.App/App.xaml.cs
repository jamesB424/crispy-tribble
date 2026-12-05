using System.Windows;
using System.Windows.Threading;
using EventTriage.App.Services;
using EventTriage.App.ViewModels;
using EventTriage.Collection;

namespace EventTriage.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        var options = StartupOptions.Parse(e.Args);
        var settings = UserSettings.Load();
        settings.DarkMode ??= ThemeManager.SystemPrefersDark();
        ThemeManager.Apply(settings.DarkMode.Value, settings.HighContrast ?? false);

        var viewModel = new MainViewModel(new EventLogCollector(), new UiServices(), AppPaths.RulesFile, options, settings, ElevationService.IsElevated());
        var window = new MainWindow { DataContext = viewModel };
        MainWindow = window;
        window.Show();

        if (options.Files.Count > 0)
            _ = viewModel.OpenFilesAsync(options.Files); // "Open with EventTriage" on an .evtx file
        else if (options.AutoScan)
            viewModel.ScanCommand.Execute(null);
    }

    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Last-resort handler: report and keep running rather than crash mid-triage.
        MessageBox.Show($"Something went wrong:\n\n{e.Exception.Message}", "EventTriage", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
