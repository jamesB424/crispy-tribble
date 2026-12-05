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

        await Round8Steps(vm, window, ui, log);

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
        fleet.ListName = "Smoke test PCs";
        fleet.SaveListCommand.Execute(null);
        if (!fleet.SavedLists.Contains("Smoke test PCs")) throw new Exception("Saving a computer list didn't work: " + fleet.StatusText);
        fleet.Show = FleetShow.Failed;
        if (fleet.Rows.Count != 1 || !fleet.Rows[0].Failed) throw new Exception("Fleet filter 'Couldn't scan' is wrong");
        fleet.Show = FleetShow.All;
        fleet.SortBy = FleetSort.Computer;
        fleet.FilterText = "no-such";
        await Idle();
        log.Add($"Fleet filtered: {fleet.StatusText}");
        if (fleet.Rows.Count != 1) throw new Exception("Fleet text filter is wrong");
        Screenshot(fleetWindow, "06b-fleet-filter.png");
        fleet.FilterText = "";
        fleet.ComputersText = "";
        fleet.SelectedList = null;
        fleet.SelectedList = "Smoke test PCs";
        if (!fleet.ComputersText.Contains("eventtriage-no-such-host")) throw new Exception("Loading a saved list didn't fill the computers");
        fleet.DeleteListCommand.Execute(null);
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

    /// <summary>Time filters, ticket formats, search online, settings and branding, hide / flag, save logs, history.</summary>
    private static async Task Round8Steps(MainViewModel vm, MainWindow window, FakeUi ui, List<string> log)
    {
        // Click an activity bar: the Events tab shows just that hour.
        var bar = vm.ActivityBars.LastOrDefault(b => b.Bucket.Events > 0) ?? throw new Exception("No activity bar with events");
        vm.FilterToBarCommand.Execute(bar);
        await Idle();
        log.Add($"Activity bar filter: {vm.ActiveFilterText} | {vm.StatusText}");
        if (vm.SelectedTab != MainViewModel.EventsTab) throw new Exception("Clicking an activity bar should open the Events tab");
        if (vm.ActiveFilterText?.Contains(bar.RangeText) != true) throw new Exception("The filter bar doesn't name the bar's period");
        var shown = vm.Groups.SelectMany(g => g.Events).ToList();
        if (shown.Count == 0) throw new Exception("Activity bar filter showed nothing");
        if (shown.Any(e => e.Time < bar.Bucket.Start || e.Time > bar.Bucket.End)) throw new Exception("Activity bar filter let other times through");
        Screenshot(window, "09-activity-filter.png");

        // What happened just before this: from the timeline if it has trouble, else from the selected event.
        object target = vm.TimelineLines.FirstOrDefault(t => t.CanLookBack) as object ?? shown[0].Time;
        vm.ShowBeforeCommand.Execute(target);
        await Idle();
        log.Add($"Before this ({target}): {vm.ActiveFilterText} | {vm.StatusText}");
        if (vm.TimeFrom is null || vm.ActiveFilterText?.Contains("10 minutes before") != true) throw new Exception("Before this didn't set a time filter");
        if (vm.Groups.SelectMany(g => g.Events).Any(e => e.Time < vm.TimeFrom || e.Time > vm.TimeTo)) throw new Exception("Before this let other times through");
        Screenshot(window, "10-before-this.png");
        vm.ClearFiltersCommand.Execute(null);
        if (vm.TimeFrom is not null || vm.ActiveFilterText is not null) throw new Exception("Show all left the time filter on");

        // Ticket formats.
        vm.CopyFormatCommand.Execute("Markdown");
        File.WriteAllText(Artifacts.PathFor("ticket-markdown.md"), ui.Clipboard ?? "");
        if (ui.Clipboard?.StartsWith("### EventTriage: ") != true) throw new Exception("Markdown summary was not copied");
        vm.CopyFormatCommand.Execute("Short");
        File.WriteAllText(Artifacts.PathFor("ticket-short.txt"), ui.Clipboard ?? "");
        if (ui.Clipboard?.StartsWith(Environment.MachineName + ": ", StringComparison.OrdinalIgnoreCase) != true) throw new Exception("Short summary was not copied: " + ui.Clipboard);

        // Search online: only the source and ID go in the address.
        var ev = vm.Groups.SelectMany(g => g.Events).First();
        vm.SearchOnlineCommand.Execute(ev);
        var url = ui.Opened.LastOrDefault() ?? "";
        log.Add($"Search online: {url}");
        if (!url.StartsWith("https://www.google.com/search?q=") || url.Contains(Environment.MachineName, StringComparison.OrdinalIgnoreCase))
            throw new Exception("Search online opened the wrong address: " + url);

        // Settings: branding, text size, ticket format.
        var logo = Artifacts.PathFor("logo.png");
        WriteLogo(logo);
        ui.SettingsAnswer = s =>
        {
            s.CompanyName = "Example IT Services";
            s.LogoPath = logo;
            s.ZoomPercent = 125;
            s.TicketFormat = EventTriage.Core.Export.TicketFormat.Markdown;
            return true;
        };
        vm.OpenSettingsCommand.Execute(null);
        vm.SelectedTab = MainViewModel.OverviewTab;
        await Idle();
        log.Add($"Settings: zoom {vm.ZoomPercent}%, copy button '{vm.CopyTicketText}'");
        if (vm.ZoomPercent != 125 || vm.CopyTicketText != "Copy for ticket (Markdown)") throw new Exception("Settings were not applied");
        Screenshot(window, "11-text-size.png");
        vm.ZoomOutCommand.Execute(null);
        if (vm.ZoomPercent != 115) throw new Exception("Ctrl+Minus didn't shrink the text");
        vm.ZoomResetCommand.Execute(null);
        ui.SavePaths.Enqueue(Artifacts.PathFor("report-branded.html"));
        vm.ExportHtmlCommand.Execute(null);
        var branded = File.ReadAllText(Artifacts.PathFor("report-branded.html"));
        if (!branded.Contains("Example IT Services") || !branded.Contains("data:image/png;base64,")) throw new Exception("HTML report isn't branded");

        // The settings window itself, and the flag dialog, for the screenshots.
        var settingsWindow = new SettingsWindow { DataContext = new SettingsViewModel(new UserSettings { CompanyName = "Example IT Services", LogoPath = logo, ZoomPercent = 100 }, ui) };
        settingsWindow.Show();
        await Idle();
        Screenshot(settingsWindow, "12-settings.png");
        settingsWindow.Close();

        // High contrast.
        ThemeManager.Apply(false, highContrast: true);
        await Idle();
        Screenshot(window, "13-high-contrast.png");
        ThemeManager.Apply(false);
        await Idle();

        // Flag one unknown error and hide another, from the app; each rescans with the new rules.json.
        var unknown = vm.Result!.Events.Where(e => e.Flag is null && e.Ignored is null)
            .GroupBy(e => (e.ProviderName, e.EventId)).Select(g => g.First()).ToList();
        log.Add($"Unflagged kinds on this PC: {unknown.Count}");
        if (unknown.Count >= 1)
        {
            var toFlag = new EventViewModel(unknown[0]);
            var flagWindow = new FlagRuleWindow { DataContext = new FlagRuleViewModel(toFlag.Source, toFlag.EventId, ["Disk / storage", "Other"]) };
            flagWindow.Show();
            await Idle();
            Screenshot(flagWindow, "14-flag-dialog.png");
            flagWindow.Close();

            ui.FlagAnswer = p => { p.Title = "Smoke test flag"; p.Severity = RuleSeverity.Low; return p; };
            await vm.FlagEventCommand.ExecuteAsync(toFlag);
            await Idle();
            log.Add($"Flag: {vm.ProgressText} | errors={string.Join("; ", ui.Errors)}");
            if (!vm.Result!.Events.Any(e => e.ProviderName == unknown[0].ProviderName && e.EventId == unknown[0].EventId && e.Flag?.Title == "Smoke test flag"))
                throw new Exception("Flag this didn't flag the event after the rescan");
        }
        if (unknown.Count >= 2)
        {
            ui.ConfirmAnswer = true;
            await vm.HideAsHarmlessCommand.ExecuteAsync(new EventViewModel(unknown[1]));
            ui.ConfirmAnswer = false;
            await Idle();
            log.Add($"Hide: {vm.ProgressText} | errors={string.Join("; ", ui.Errors)}");
            if (!vm.Result!.IgnoredEvents.Any(e => e.ProviderName == unknown[1].ProviderName && e.EventId == unknown[1].EventId))
                throw new Exception("Hide as harmless didn't hide the event after the rescan");
        }

        // Save this PC's logs.
        var zip = Artifacts.PathFor("logs.zip");
        if (!vm.SaveLogsCommand.CanExecute(null)) throw new Exception("Save logs should be available for this PC");
        await vm.SaveLogsToAsync(zip);
        using (var archive = System.IO.Compression.ZipFile.OpenRead(zip))
        {
            var names = archive.Entries.Select(e => e.FullName).ToList();
            log.Add($"Logs zip: {new FileInfo(zip).Length:N0} bytes: {string.Join(", ", names.Where(n => !n.Contains('/')))} | {vm.ProgressText}");
            if (!names.Contains("System.evtx") || !names.Contains("Application.evtx") || !names.Contains("report.html"))
                throw new Exception("The logs zip is missing files: " + string.Join(", ", names));
        }

        // History: a few scans of this PC give dots and a trend.
        await vm.ScanCommand.ExecuteAsync(null);
        await Idle();
        log.Add($"History: {vm.HistoryDots.Count} dot(s), {vm.TrendText}");
        if (!vm.HasHistory || vm.TrendText is null) throw new Exception("No history after several scans of this PC");
        vm.SelectedTab = MainViewModel.OverviewTab;
        await Idle();
        Screenshot(window, "15-history.png");

        // Window position is remembered.
        vm.SavePlacement(10, 20, 1200, 800, false);
        if (vm.SavedPlacement is not { Width: 1200 }) throw new Exception("Window placement wasn't saved");
    }

    /// <summary>A small solid PNG to stand in for a company logo.</summary>
    private static void WriteLogo(string path)
    {
        var bitmap = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, new byte[] { 200, 90, 40, 255, 200, 90, 40, 255, 200, 90, 40, 255, 200, 90, 40, 255 }, 8);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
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
