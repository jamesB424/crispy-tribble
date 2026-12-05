using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using EventTriage.App;
using EventTriage.App.Services;
using EventTriage.App.ViewModels;
using EventTriage.Collection;
using EventTriage.Core.Models;
using Xunit.Abstractions;

namespace EventTriage.SmokeTests;

/// <summary>
/// Opens the real MainWindow, runs a real scan, exercises filters/exports/dark mode,
/// fails on any WPF binding error, and saves screenshots as CI artifacts.
/// </summary>
public class UiSmokeTests(ITestOutputHelper output)
{
    [SmokeFact]
    public void Main_window_scans_filters_exports_and_themes()
    {
        SyntheticEvents.EnsureWritten();

        var bindingErrors = new BindingErrorListener();
        Exception? failure = null;
        var log = new List<string>();

        var thread = new Thread(() =>
        {
            try
            {
                PresentationTraceSources.Refresh();
                PresentationTraceSources.DataBindingSource.Listeners.Add(bindingErrors);
                PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;

                var app = new App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                app.DispatcherUnhandledException += (_, e) => { failure ??= e.Exception; e.Handled = true; app.Dispatcher.InvokeShutdown(); };

                var ui = new FakeUi();
                var settings = new UserSettings { DarkMode = false };
                ThemeManager.Apply(false);
                var vm = new MainViewModel(new EventLogCollector(), ui, Path.Combine(Artifacts.Dir, "rules.json"),
                    new StartupOptions(null, TimeWindow.OneDay, AutoScan: false), settings, ElevationService.IsElevated(), new FakeUpdates());
                var window = new MainWindow { DataContext = vm, Width = 1440, Height = 900, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
                window.Show();

                app.Dispatcher.InvokeAsync(async () =>
                {
                    try
                    {
                        await RunScenario(vm, window, ui, log);
                    }
                    catch (Exception ex)
                    {
                        failure ??= ex;
                    }
                    finally
                    {
                        window.Close();
                        app.Dispatcher.InvokeShutdown();
                    }
                });

                Dispatcher.Run();
            }
            catch (Exception ex)
            {
                failure ??= ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(5)), "UI scenario timed out");

        foreach (var line in log) output.WriteLine(line);
        foreach (var e in bindingErrors.Messages) output.WriteLine("BINDING: " + e);
        File.WriteAllLines(Artifacts.PathFor("binding-errors.txt"), bindingErrors.Messages);

        if (failure is not null) throw new Exception("UI scenario failed", failure);
        Assert.DoesNotContain(bindingErrors.Messages, m => m.Contains("System.Windows.Data Error"));
    }

    private static async Task RunScenario(MainViewModel vm, MainWindow window, FakeUi ui, List<string> log)
    {
        await Idle();
        Screenshot(window, "01-startup.png");

        // Loading state: grab the scanning panel part-way through.
        var scan = vm.ScanCommand.ExecuteAsync(null);
        await Task.Delay(400);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (vm.IsBusy) Screenshot(window, "00-scanning.png");
        log.Add($"Scanning steps so far: {string.Join(" | ", vm.ScanSteps)}");
        await scan;
        await Idle();
        log.Add($"Scan: {vm.ProgressText} | {vm.StatusText} | error={vm.ErrorMessage} | logs={vm.LogWarning}");
        log.Add(vm.TopIssuesLine);
        if (vm.ErrorMessage is not null) throw new Exception("Scan reported an error: " + vm.ErrorMessage);
        if (vm.Result is null) throw new Exception("No result after scan");
        if (vm.Groups.Count == 0) throw new Exception("No groups shown after scan");

        // Overview first: big status and problem cards. Open the first card to show its detail.
        if (vm.SelectedTab != MainViewModel.OverviewTab) throw new Exception("Should start on the Overview");
        log.Add($"Overview: {vm.Headline} | {vm.ShortSummary} | {vm.ProblemCards.Count} card(s)");
        if (vm.ProblemCards.FirstOrDefault() is { } card)
        {
            card.ToggleCommand.Execute(null);
            if (!card.IsExpanded) throw new Exception("Clicking a problem card did not open it");
            log.Add($"Fix buttons on '{card.Title}': {string.Join(", ", card.Actions.Select(a => a.Label))}");
            if (card.Actions.Count == 0) throw new Exception("A problem card on this PC has no fix buttons");
            var action = card.Actions.FirstOrDefault(a => a.Confirm is null) ?? card.Actions[0];
            ui.ConfirmAnswer = false; // never actually change the CI runner
            vm.RunFixCommand.Execute(action);
            log.Add($"Fix '{action.Label}': launched={string.Join(";", ui.Launched)} | {vm.ProgressText}");
            if (action.Confirm is null && ui.Launched.Count != 1) throw new Exception("Fix button did not launch its tool");
            if (action.Confirm is not null && ui.Launched.Count != 0) throw new Exception("A fix that changes the PC ran without asking");
        }
        log.Add($"Activity bars: {vm.ActivityBars.Count}, {vm.ActivityBars.Sum(b => b.Bucket.Events)} events, {vm.ActivityStartText} to {vm.ActivityEndText}");
        if (vm.ActivityBars.Count != 24) throw new Exception("Expected 24 hourly activity bars for the last 24 hours");
        log.Add($"Health tiles: {vm.Health.Count}; all clear: {vm.IsAllClear}");
        if (vm.Health.Count == 0) throw new Exception("No health tiles on the Overview");
        await Idle();
        Screenshot(window, "02-scan-light.png");

        vm.SelectedTab = MainViewModel.MoreTab;
        await Idle();
        Screenshot(window, "02c-timeline.png");

        // Events tab: expand a flagged group and select an event so the detail pane is populated.
        vm.SelectedTab = MainViewModel.EventsTab;
        var group = vm.Groups.FirstOrDefault(g => g.Source == "Application Error") ?? vm.Groups.First();
        group.IsExpanded = true;
        await Idle();
        group.SelectedEvent = group.Events.First();
        await Idle();
        if (vm.SelectedEvent is null) throw new Exception("Selecting a row did not update the detail pane");
        Screenshot(window, "02b-events-light.png");

        // Search filter (debounced).
        vm.SearchText = "EventTriageSmoke";
        await Task.Delay(600);
        await Idle();
        log.Add($"Search: {vm.StatusText}");
        if (!vm.Groups.SelectMany(g => g.Events).Any()) throw new Exception("Search for the synthetic event found nothing");
        Screenshot(window, "03-search.png");
        vm.ClearFiltersCommand.Execute(null);

        // Category tile filter.
        var tile = vm.Tiles.First(t => t.Category == "App crashes / hangs");
        vm.SelectedTab = MainViewModel.OverviewTab;
        vm.ToggleCategoryCommand.Execute(tile);
        await Idle();
        if (vm.SelectedTab != MainViewModel.EventsTab) throw new Exception("Clicking a category should open the Events tab");
        if (vm.Groups.SelectMany(g => g.Events).Any(e => e.Category != tile.Category)) throw new Exception("Category filter let other events through");
        log.Add($"Filter bar: {vm.ActiveFilterText}");
        if (vm.ActiveFilterText?.Contains(tile.Category) != true) throw new Exception("The Events tab doesn't say which filter is on");
        Screenshot(window, "03b-chip-filter.png");
        vm.ClearFiltersCommand.Execute(null);
        if (vm.ActiveFilterText is not null) throw new Exception("Show all left a filter on");

        // Known-harmless toggle.
        vm.ShowHarmless = true;
        await Idle();
        log.Add($"Show harmless: {vm.StatusText}");
        vm.ShowHarmless = false;
        await Idle();

        // Baseline: save, compare, filter to "since", clear.
        vm.SaveBaselineCommand.Execute(null);
        await Idle();
        if (vm.Comparison is null) throw new Exception("No comparison after saving a baseline: " + string.Join("; ", ui.Errors));
        log.Add($"Baseline: {vm.Comparison.Headline}");
        vm.SinceBaselineOnly = true;
        await Idle();
        log.Add($"Since baseline only: {vm.StatusText}");
        vm.ClearBaselineCommand.Execute(null);
        await Idle();
        if (vm.Comparison is not null || vm.SinceBaselineOnly) throw new Exception("Clear baseline left a comparison behind");

        // Exports.
        vm.CopySummaryCommand.Execute(null);
        File.WriteAllText(Artifacts.PathFor("ticket-summary.txt"), ui.Clipboard ?? "(nothing copied)");
        if (ui.Clipboard?.Contains("EventTriage summary") != true) throw new Exception("Ticket summary was not copied");

        ui.SavePaths.Enqueue(Artifacts.PathFor("report.csv"));
        vm.ExportCsvCommand.Execute(null);
        ui.SavePaths.Enqueue(Artifacts.PathFor("report.html"));
        vm.ExportHtmlCommand.Execute(null);
        if (!File.Exists(Artifacts.PathFor("report.csv")) || !File.Exists(Artifacts.PathFor("report.html")))
            throw new Exception("Exports were not written: " + string.Join("; ", ui.Errors));

        // Dark mode.
        group = vm.Groups.FirstOrDefault(g => g.Source == "Application Error") ?? vm.Groups.First();
        group.IsExpanded = true;
        group.SelectedEvent = group.Events.First();
        vm.SelectedTab = MainViewModel.OverviewTab;
        vm.IsDarkMode = true;
        await Idle();
        Screenshot(window, "04-scan-dark.png");
        vm.SelectedTab = MainViewModel.EventsTab;
        await Idle();
        Screenshot(window, "04b-events-dark.png");
        vm.IsDarkMode = false;
        await Idle();

        // Window switch and rescan.
        vm.SelectedWindow = TimeWindow.OneHour;
        await vm.ScanCommand.ExecuteAsync(null);
        await Idle();
        log.Add($"1h rescan: {vm.StatusText}");

        // Since last boot.
        vm.SelectedWindow = TimeWindow.SinceBoot;
        await vm.ScanCommand.ExecuteAsync(null);
        await Idle();
        log.Add($"Since boot: {vm.Result?.Window.Label} | {vm.ShortSummary}");
        if (vm.Result?.Window.Label.StartsWith("Since last boot (") != true) throw new Exception("Since last boot did not resolve: " + vm.Result?.Window.Label);

        // Custom range: the date pickers show, and the result covers those days.
        vm.SelectedWindow = TimeWindow.Custom;
        vm.CustomFrom = DateTime.Today.AddDays(-2);
        vm.CustomTo = DateTime.Today;
        await Idle();
        if (!vm.IsCustomWindow) throw new Exception("Custom range didn't switch on the date pickers");
        Screenshot(window, "05b-custom-range.png");
        await vm.ScanCommand.ExecuteAsync(null);
        await Idle();
        log.Add($"Custom range: {vm.Result?.Window.Label} | {vm.ShortSummary}");
        // The window is measured back from when the scan started, a moment before the result's timestamp.
        if (vm.Result is null || vm.Result.Window.IsCustom ||
            (vm.Result.Window.StartAt(vm.Result.CollectedAt) - DateTime.Today.AddDays(-2)).Duration() > TimeSpan.FromMinutes(1))
            throw new Exception("Custom range scan used the wrong window: " + vm.Result?.Window.Label);
        vm.SelectedWindow = TimeWindow.OneDay;

        // Saved .evtx file, as a customer would send it.
        var evtx = SavedLogs.Export("Application");
        ui.OpenPaths.Enqueue([evtx]);
        await vm.OpenFilesCommand.ExecuteAsync(null);
        await Idle();
        log.Add($"Saved log: {vm.Result?.Window.Label} | {vm.ShortSummary} | {vm.ErrorMessage}");
        if (vm.Result?.Machine.IsFromFile != true) throw new Exception("Opening an .evtx file did not show it: " + vm.ErrorMessage);
        if (vm.FileBannerText is null) throw new Exception("No banner saying this is a saved log");
        if (vm.ProblemCards.Any(c => c.HasActions)) throw new Exception("Fix buttons shown for a saved log");
        Screenshot(window, "07-saved-log.png");
        vm.ScanThisComputerCommand.Execute(null);
        while (vm.IsBusy) await Task.Delay(100);
        await Idle();
        if (vm.LoadedFiles.Count != 0) throw new Exception("Scanning this computer kept the saved-log banner");

        // Update check (fake GitHub answer).
        await vm.CheckForUpdatesCommand.ExecuteAsync(null);
        await Idle();
        log.Add($"Update check: {vm.UpdateText} {vm.UpdateUrl}");
        if (vm.UpdateUrl is null) throw new Exception("Update check didn't offer the newer version");

        // Bad remote name shows the error banner instead of crashing.
        vm.ComputerName = "eventtriage-no-such-host";
        await vm.ScanCommand.ExecuteAsync(null);
        await Idle();
        log.Add($"Remote error banner: {vm.ErrorMessage}");
        if (vm.ErrorMessage is null) throw new Exception("Unreachable remote computer did not show an error");
        Screenshot(window, "05-remote-error.png");
        vm.ComputerName = "";

        // Several PCs: this computer plus one that doesn't exist, in one table. Runs last: placed before the
        // dark-mode step, WPF logged DataGrid RelativeSource errors (row header / details presenter) from the
        // main window's event grids being rebuilt while the second window was open.
        vm.OpenFleetCommand.Execute(null);
        var fleet = ui.Fleets.Single();
        var fleetWindow = new FleetWindow { DataContext = fleet, Width = 1200, Height = 640, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
        fleetWindow.Show();
        fleet.ComputersText = Environment.MachineName + Environment.NewLine + "eventtriage-no-such-host";
        fleet.SkipHealth = true;
        await fleet.ScanCommand.ExecuteAsync(null);
        await Idle();
        log.Add($"Fleet: {fleet.StatusText}");
        foreach (var r in fleet.Rows) log.Add($"  {r.StatusWord} {r.Computer}: {r.Headline}");
        if (fleet.Rows.Count != 2 || fleet.Rows.Count(r => r.Failed) != 1)
            throw new Exception("Multi-PC scan should show one scanned and one failed computer: " + fleet.StatusText);
        Screenshot(fleetWindow, "06-fleet.png");
        ui.SavePaths.Enqueue(Artifacts.PathFor("fleet.html"));
        fleet.SaveHtmlCommand.Execute(null);
        if (!File.Exists(Artifacts.PathFor("fleet.html"))) throw new Exception("Fleet HTML was not written: " + string.Join("; ", ui.Errors));
        fleetWindow.Close();

        // Compare with another PC: this one again, plus a saved log of it.
        vm.OpenCompareCommand.Execute(null);
        var compare = ui.Compares.Single();
        var compareWindow = new CompareWindow { DataContext = compare, Width = 1100, Height = 700, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
        compareWindow.Show();
        ui.OpenPaths.Enqueue([SavedLogs.Export("System"), evtx]);
        await compare.OpenFilesCommand.ExecuteAsync(null);
        await Idle();
        log.Add($"Compare: {compare.StatusText}");
        foreach (var section in compare.Sections)
            foreach (var r in section.Rows) log.Add($"  [{section.Name}] {r.Item}: {r.Left} | {r.Right}");
        if (!compare.HasComparison) throw new Exception("Compare did not produce a comparison: " + compare.StatusText);
        Screenshot(compareWindow, "08-compare.png");
        compare.CopyCommand.Execute(null);
        if (ui.Clipboard?.Contains(" vs ") != true) throw new Exception("Comparison was not copied");
        compareWindow.Close();
    }

    private static async Task Idle()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(150);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Renders the client area (with the window background) to a PNG.</summary>
    private static void Screenshot(Window window, string name)
    {
        window.UpdateLayout();
        if (window.Content is not FrameworkElement content) return;
        var w = (int)Math.Ceiling(content.ActualWidth);
        var h = (int)Math.Ceiling(content.ActualHeight);
        const double scale = 1.5;

        var visual = new DrawingVisual();
        using (var ctx = visual.RenderOpen())
        {
            ctx.DrawRectangle(window.Background, null, new Rect(0, 0, w, h));
            ctx.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, w, h));
        }

        var bitmap = new RenderTargetBitmap((int)(w * scale), (int)(h * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Artifacts.PathFor(name));
        encoder.Save(stream);
    }

    private sealed class BindingErrorListener : TraceListener
    {
        private readonly object _gate = new();
        private string _pending = "";
        public List<string> Messages { get; } = [];

        public override void Write(string? message)
        {
            lock (_gate) _pending += message;
        }

        public override void WriteLine(string? message)
        {
            lock (_gate)
            {
                Messages.Add(_pending + message);
                _pending = "";
            }
        }
    }
}
