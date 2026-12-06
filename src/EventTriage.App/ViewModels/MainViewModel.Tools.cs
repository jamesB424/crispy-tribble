using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EventTriage.App.Services;
using EventTriage.Collection;
using EventTriage.Core.Analysis;
using EventTriage.Core.Export;
using EventTriage.Core.History;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.App.ViewModels;

/// <summary>
/// Round 8 tools: time filters ("what happened before this", activity bars), hide / flag from the app, search online,
/// save logs, history trend, settings, ticket formats, text size and remembering the window.
/// </summary>
public sealed partial class MainViewModel
{
    // ---- Time filter: "What happened before this" and clickable activity bars ----

    public static readonly TimeSpan LookBack = TimeSpan.FromMinutes(10);

    [ObservableProperty]
    private DateTime? _timeFrom;

    [ObservableProperty]
    private DateTime? _timeTo;

    /// <summary>"10 minutes before 14:32" or "Tue 14:00 to Tue 15:00" in the filter bar; null when no time filter.</summary>
    [ObservableProperty]
    private string? _timeFilterLabel;

    private void ClearTimeFilter()
    {
        TimeFrom = null;
        TimeTo = null;
        TimeFilterLabel = null;
    }

    /// <summary>Shows the Events tab limited to a period. Other filters are cleared so nothing is hidden by accident.</summary>
    public void FilterToTime(DateTime from, DateTime to, string label)
    {
        if (Result is null) return;
        foreach (var t in Tiles) t.IsSelected = false;
        _searchDebounce?.Cancel();
        SearchText = "";
        FlaggedOnly = false;
        SinceBaselineOnly = false;
        TimeFrom = from;
        TimeTo = to;
        TimeFilterLabel = label;
        ApplyFilter();
        foreach (var g in Groups) g.IsExpanded = true;
        SelectedTab = EventsTab;
    }

    /// <summary>The 10 minutes before a crash, restart or finding (and a minute after, for events logged at boot).</summary>
    [RelayCommand]
    private void ShowBefore(object? item)
    {
        DateTime? at = item switch
        {
            TimelineRowViewModel row => row.Time,
            ProblemCardViewModel card => card.Time,
            DateTime t => t,
            _ => null,
        };
        if (at is not { } when) return;
        FilterToTime(when - LookBack, when.AddMinutes(1), $"10 minutes before {when:HH:mm}" + (when.Date == DateTime.Today ? "" : $" on {when:d MMM}"));
    }

    [RelayCommand]
    private void FilterToBar(ActivityBarViewModel? bar)
    {
        if (bar is null || bar.Bucket.Events == 0) return;
        FilterToTime(bar.Bucket.Start, bar.Bucket.End, bar.RangeText);
    }

    // ---- Hide as harmless / Flag this (writes rules.json) ----

    [RelayCommand]
    private async Task HideAsHarmlessAsync(EventViewModel? e)
    {
        if (e is null || IsBusy) return;
        if (!_ui.Confirm("Hide as harmless",
                $"Hide every {e.Source} event {e.EventId} from now on?\n\n" +
                $"This adds it to your known-harmless list in rules.json ({_rulesPath}), created if needed. " +
                "They'll still be counted, and Show harmless brings them back. Edit rules.json to undo it."))
            return;
        var entry = RuleFileEditor.IgnoreFor(e.Model, $"Marked harmless in EventTriage on {DateTime.Today:yyyy-MM-dd}.");
        if (await EditRulesAsync(json => RuleFileEditor.AddIgnore(json, entry)))
            ProgressText = $"{e.Source} {e.EventId} is now hidden as harmless.";
    }

    [RelayCommand]
    private async Task FlagEventAsync(EventViewModel? e)
    {
        if (e is null || IsBusy) return;
        var categories = _analyzer.Engine.RuleSet.Categories.Concat(["Other"]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var answer = _ui.AskFlagRule(new FlagRuleViewModel(e.Source, e.EventId, categories));
        if (answer is null) return;
        var rule = RuleFileEditor.RuleFor(e.Model, answer.Category, answer.Severity, answer.Title, answer.Explanation, answer.Fix);
        if (await EditRulesAsync(json => RuleFileEditor.AddRule(json, rule)))
            ProgressText = $"{e.Source} {e.EventId} is now flagged as {rule.DisplayTitle}.";
    }

    /// <summary>Applies the edit to rules.json, then scans the same input again so the change shows.</summary>
    private async Task<bool> EditRulesAsync(Func<string, string> edit)
    {
        try
        {
            RuleFileEditor.AddToFile(_rulesPath, edit);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or RuleSetException)
        {
            _ui.ShowError("Couldn't change rules.json",
                $"{ex.Message}\n\nIf EventTriage is in Program Files, run it as administrator once, or copy it to a folder you can write to.");
            return false;
        }
        var selected = SelectedTab;
        await RescanAsync();
        SelectedTab = selected;
        return true;
    }

    // ---- Search online (source and event ID only) ----

    [RelayCommand]
    private void SearchOnline(EventViewModel? e)
    {
        if (e is null) return;
        _ui.OpenWithShell(WebSearch.UrlFor(e.Provider, e.EventId));
        ProgressText = $"Searching the web for {WebSearch.QueryFor(e.Provider, e.EventId)}.";
    }

    // ---- Save this PC's logs (.zip) ----

    /// <summary>Only for a live scan of this PC: the logs are exported here.</summary>
    public bool CanSaveLogs() => Result is { Machine: { IsRemote: false, IsFromFile: false } } && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanSaveLogs))]
    private async Task SaveLogsAsync()
    {
        if (Result is not { } r) return;
        var path = _ui.PickSaveFile("Save this PC's logs for later", "Zip file (*.zip)|*.zip", DefaultExportName("zip"));
        if (path is null) return;
        await SaveLogsToAsync(path);
    }

    /// <summary>Also used by the smoke test, which can't click through a Save dialog.</summary>
    public async Task SaveLogsToAsync(string path)
    {
        if (Result is not { } r) return;
        ProgressText = "Saving logs...";
        try
        {
            var end = r.CollectedAt - r.Window.EndOffset;
            var start = r.CollectedAt - r.Window.Duration;
            var notes = await LogArchive.SaveAsync(path, start, end,
            [
                ("report.html", HtmlReportBuilder.Build(r, branding: Branding())),
                ("ticket-summary.txt", TicketSummaryBuilder.Build(r, comparison: Comparison)),
            ], CancellationToken.None);
            ProgressText = $"Saved {path}" + (notes.Count > 0 ? $" ({string.Join("; ", notes)})" : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _ui.ShowError("Save logs", $"Could not save {path}:\n{ex.Message}");
            ProgressText = "Saving logs failed.";
        }
    }

    // ---- Ticket formats ----

    public TicketFormat DefaultTicketFormat => Enum.TryParse<TicketFormat>(_settings.TicketFormat, out var f) ? f : TicketFormat.Plain;

    public string CopyTicketText => DefaultTicketFormat == TicketFormat.Plain ? "Copy for ticket" : $"Copy for ticket ({TicketFormats.Label(DefaultTicketFormat)})";

    [RelayCommand(CanExecute = nameof(CanExport))]
    private void CopyFormat(string? format)
    {
        if (Enum.TryParse<TicketFormat>(format, ignoreCase: true, out var f)) CopyAs(f);
    }

    private void CopyAs(TicketFormat format)
    {
        if (Result is null) return;
        var text = TicketFormats.Build(Result, format, Comparison);
        ProgressText = _ui.SetClipboardText(text)
            ? format == TicketFormat.Plain ? "Summary copied. Paste it into the ticket." : $"{TicketFormats.Label(format)} summary copied."
            : "Clipboard is busy; try again.";
    }

    // ---- Branding and settings ----

    public ReportBranding? Branding()
    {
        var b = ReportBranding.From(_settings.CompanyName, _settings.LogoPath);
        return b.IsEmpty ? null : b;
    }

    [RelayCommand]
    private void OpenSettings()
    {
        var vm = new SettingsViewModel(_settings, _ui);
        if (!_ui.ShowSettings(vm)) return;
        vm.SaveTo(_settings);
        ZoomPercent = Math.Clamp(vm.ZoomPercent, MinZoom, MaxZoom);
        _ui.ApplyTheme(IsDarkMode, vm.HighContrast);
        OnPropertyChanged(nameof(CopyTicketText));
        ProgressText = "Settings saved.";
    }

    // ---- Text size ----

    public const int MinZoom = 80, MaxZoom = 200;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Zoom))]
    private int _zoomPercent = 100;

    /// <summary>Scale for the whole window's layout (Ctrl+Plus, Ctrl+Minus, Ctrl+0).</summary>
    public double Zoom => ZoomPercent / 100.0;

    partial void OnZoomPercentChanged(int value)
    {
        if (_settings.ZoomPercent == value) return;
        _settings.ZoomPercent = value;
        _settings.Save();
    }

    [RelayCommand]
    private void ZoomIn() => ZoomPercent = Math.Min(MaxZoom, ZoomPercent + 10);

    [RelayCommand]
    private void ZoomOut() => ZoomPercent = Math.Max(MinZoom, ZoomPercent - 10);

    [RelayCommand]
    private void ZoomReset() => ZoomPercent = 100;

    // ---- History per PC ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHistory))]
    private IReadOnlyList<HistoryDotViewModel> _historyDots = [];

    public bool HasHistory => HistoryDots.Count > 1;

    [ObservableProperty]
    private string? _trendText;

    [ObservableProperty]
    private Trend _trend;

    /// <summary>Adds this scan to the PC's history file (live scans only) and works out the trend.</summary>
    private void RecordHistory(TriageResult result)
    {
        if (result.Machine.IsFromFile)
        {
            HistoryDots = [];
            TrendText = null;
            Trend = Trend.None;
            return;
        }
        IReadOnlyList<HistoryEntry> history;
        try
        {
            history = ScanHistory.Append(ScanHistory.PathFor(AppPaths.SettingsDirectory, result.Machine.ComputerName), HistoryEntry.From(result));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            history = [HistoryEntry.From(result)];
        }
        HistoryDots = history.TakeLast(12).Select(h => new HistoryDotViewModel(h)).ToList();
        Trend = ScanHistory.TrendOf(history);
        TrendText = history.Count > 1 ? ScanHistory.Describe(history) : null;
    }

    // ---- Remember the window ----

    partial void OnSelectedWindowChanged(TimeWindow value)
    {
        if (value.IsCustom || value.IsFromFile) return;
        var code = StartupOptions.CodeFor(value);
        if (_settings.LastWindow == code) return;
        _settings.LastWindow = code;
        _settings.Save();
    }

    partial void OnSelectedTabChanged(int value) => _settings.LastTab = value;

    /// <summary>The saved window position, or null for the first run.</summary>
    public (double Left, double Top, double Width, double Height, bool Maximized)? SavedPlacement =>
        _settings is { WindowLeft: { } l, WindowTop: { } t, WindowWidth: { } w, WindowHeight: { } h } ? (l, t, w, h, _settings.WindowMaximized) : null;

    /// <summary>Called when the window closes.</summary>
    public void SavePlacement(double left, double top, double width, double height, bool maximized)
    {
        _settings.WindowLeft = left;
        _settings.WindowTop = top;
        _settings.WindowWidth = width;
        _settings.WindowHeight = height;
        _settings.WindowMaximized = maximized;
        _settings.LastTab = SelectedTab;
        _settings.Save();
    }
}
