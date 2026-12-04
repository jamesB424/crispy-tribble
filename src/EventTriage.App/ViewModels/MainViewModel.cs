using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EventTriage.App.Services;
using EventTriage.Collection;
using EventTriage.Core.Analysis;
using EventTriage.Core.Baselines;
using EventTriage.Core.Export;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly IEventCollector _collector;
    private readonly IUiServices _ui;
    private readonly string _rulesPath;
    private readonly UserSettings _settings;
    private TriageAnalyzer _analyzer = null!;
    private CancellationTokenSource? _searchDebounce;
    private Dictionary<TriageEvent, EventViewModel> _eventVms = new();

    public MainViewModel(IEventCollector collector, IUiServices ui, string rulesPath, StartupOptions options, UserSettings settings, bool isElevated)
    {
        _collector = collector;
        _ui = ui;
        _rulesPath = rulesPath;
        _settings = settings;
        IsElevated = isElevated;
        IsDarkMode = settings.DarkMode ?? false;
        ComputerName = options.ComputerName ?? "";
        SelectedWindow = options.Window;
        LoadRules();
    }

    public IReadOnlyList<TimeWindow> TimeWindows => TimeWindow.All;

    public bool IsElevated { get; }
    public string ElevationText => IsElevated ? "Running as administrator" : "Standard user";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRemote), nameof(ShowSecurityBanner))]
    private string _computerName = "";

    [ObservableProperty]
    private TimeWindow _selectedWindow = TimeWindow.OneDay;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReloadRulesCommand), nameof(CopySummaryCommand), nameof(ExportCsvCommand), nameof(ExportHtmlCommand), nameof(SaveBaselineCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _progressText = "Ready.";

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private string? _rulesWarning;

    [ObservableProperty]
    private string? _logWarning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult), nameof(EventsTabText))]
    [NotifyCanExecuteChangedFor(nameof(CopySummaryCommand), nameof(ExportCsvCommand), nameof(ExportHtmlCommand), nameof(SaveBaselineCommand))]
    private TriageResult? _result;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveTiles), nameof(HasActiveTiles))]
    private ObservableCollection<CategoryTileViewModel> _tiles = [];

    /// <summary>Only the categories with something in them, so the dashboard isn't a wall of zeros.</summary>
    public IReadOnlyList<CategoryTileViewModel> ActiveTiles => Tiles.Where(t => t.Count > 0).ToList();

    public bool HasActiveTiles => ActiveTiles.Count > 0;

    [ObservableProperty]
    private ObservableCollection<GroupViewModel> _groups = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProblemHealth), nameof(FineHealthText))]
    private IReadOnlyList<HealthItemViewModel> _health = [];

    /// <summary>Health checks that aren't green, shown as cards. The green ones collapse into <see cref="FineHealthText"/>.</summary>
    public IReadOnlyList<HealthItemViewModel> ProblemHealth => Health.Where(h => !h.IsUnknown && h.Status != StatusColor.Green).ToList();

    public string? FineHealthText
    {
        get
        {
            var fine = Health.Where(h => !h.IsUnknown && h.Status == StatusColor.Green).Select(h => h.Name).ToList();
            return fine.Count == 0 ? null : "\u2713 Fine: " + string.Join(", ", fine);
        }
    }

    /// <summary>"Needs attention" / "A few things to fix" / "Looks healthy".</summary>
    [ObservableProperty]
    private string _headline = "Not scanned yet";

    /// <summary>One plain sentence under the headline.</summary>
    [ObservableProperty]
    private string _verdictSentence = "Press Scan to check this computer's event logs.";

    [ObservableProperty]
    private EventViewModel? _selectedEvent;

    [ObservableProperty]
    private string _topIssuesLine = "Not scanned yet.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusGlyph))]
    private StatusColor _overallStatus = StatusColor.Green;

    [ObservableProperty]
    private string _statusText = "";

    [ObservableProperty]
    private bool _isFiltered;

    [ObservableProperty]
    private string? _emptyMessage = "Scanning starts automatically. Press Scan (F5) to run again.";

    /// <summary>Free-text search across source, ID, level, message and flag text.</summary>
    [ObservableProperty]
    private string _searchText = "";

    [ObservableProperty]
    private bool _flaggedOnly;

    /// <summary>Comparison with the saved baseline for this computer, if there is one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBaseline))]
    private BaselineComparison? _comparison;

    [ObservableProperty]
    private bool _sinceBaselineOnly;

    public bool HasBaseline => Comparison is not null;

    partial void OnSinceBaselineOnlyChanged(bool value) => ApplyFilter();

    /// <summary>Include events hidden by the known-harmless list.</summary>
    [ObservableProperty]
    private bool _showHarmless;

    [ObservableProperty]
    private string _showHarmlessText = "Show harmless";

    [ObservableProperty]
    private bool _isDarkMode;

    public bool HasResult => Result is not null;

    public string EventsTabText => Result is null ? "Events" : $"Events ({Result.Events.Count})";

    partial void OnIsDarkModeChanged(bool value)
    {
        _ui.ApplyTheme(value);
        _settings.DarkMode = value;
        _settings.Save();
    }

    partial void OnFlaggedOnlyChanged(bool value) => ApplyFilter();

    partial void OnShowHarmlessChanged(bool value) => ApplyFilter();

    partial void OnSearchTextChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value)) SelectedTab = EventsTab;
        _ = DebouncedFilterAsync();
    }

    public const int OverviewTab = 0, EventsTab = 1, MoreTab = 2;

    /// <summary>0 Overview (status and problem cards), 1 Events (grouped list and detail), 2 Timeline and more.</summary>
    [ObservableProperty]
    private int _selectedTab;

    /// <summary>Findings and the health checks that aren't fine, as icon cards for the Overview.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblemCards))]
    private IReadOnlyList<ProblemCardViewModel> _problemCards = [];

    public bool HasProblemCards => ProblemCards.Count > 0;

    /// <summary>Big status icon: check mark, warning or error.</summary>
    public string StatusGlyph => OverallStatus switch
    {
        StatusColor.Red => Glyphs.Error,
        StatusColor.Amber => Glyphs.Warning,
        _ => Glyphs.Ok,
    };

    /// <summary>"3 problems · 6 health checks OK · 41 events, last 24 hours".</summary>
    [ObservableProperty]
    private string _shortSummary = "Press Scan to check this computer.";

    /// <summary>Waits for a short pause in typing before refiltering large result sets.</summary>
    private async Task DebouncedFilterAsync()
    {
        _searchDebounce?.Cancel();
        var cts = _searchDebounce = new CancellationTokenSource();
        try
        {
            await Task.Delay(250, cts.Token);
        }
        catch (TaskCanceledException)
        {
            return;
        }
        ApplyFilter();
    }

    /// <summary>Security is skipped locally without elevation; remote access depends on rights on that machine.</summary>
    public bool IsRemote => CollectionRequest.IsRemoteName(ComputerName);

    public bool ShowSecurityBanner => !IsElevated && !IsRemote;

    public string RulesPath => _rulesPath;

    private void LoadRules()
    {
        var set = RuleSetLoader.LoadOrDefault(_rulesPath, out var warning);
        RulesWarning = warning;
        _analyzer = new TriageAnalyzer(new RuleEngine(set));
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task ScanAsync(CancellationToken ct)
    {
        IsBusy = true;
        ErrorMessage = null;
        LogWarning = null;
        ProgressPercent = 0;
        ProgressText = "Starting scan...";

        var computer = string.IsNullOrWhiteSpace(ComputerName) ? null : ComputerName.Trim();
        var window = SelectedWindow;
        var request = new CollectionRequest
        {
            Window = window,
            Engine = _analyzer.Engine,
            ComputerName = computer,
        };
        request = request with
        {
            IncludeSecurity = request.IsRemote || IsElevated,
            SecuritySkipReason = "not running as administrator",
        };

        var progress = new Progress<CollectionProgress>(p =>
        {
            ProgressText = p.Message;
            ProgressPercent = p.Percent;
        });

        try
        {
            var machineTask = Task.Run(() => request.IsRemote
                ? MachineInfoProvider.GetRemote(computer!)
                : MachineInfoProvider.GetLocal(), ct);

            // Health checks (WMI/registry) run alongside event collection.
            var healthTask = Task.Run(async () =>
            {
                var m = await machineTask;
                return HealthCollector.Collect(computer, m.Uptime, ct);
            }, ct);

            var crashTask = Task.Run(() => CrashCollector.Collect(computer, window, DateTime.Now, ct), ct);
            var gpuTask = Task.Run(() => GpuCollector.Collect(computer, window, DateTime.Now, ct), ct);

            var collected = await _collector.CollectAsync(request, progress, ct);
            var machine = await machineTask;
            ProgressText = "Checking disk, update and antivirus health...";
            var health = await healthTask;
            ProgressText = "Reading crash dumps and Reliability Monitor...";
            var crashes = await crashTask;
            ProgressText = "Checking graphics driver, live dumps and AMD/NVIDIA logs...";
            var gpu = await gpuTask;
            ProgressText = "Analysing...";
            var analyzer = _analyzer;
            var result = await Task.Run(() => analyzer.Analyze(collected.Events, machine, window, DateTime.Now, IsElevated, collected.LogStatuses, health, crashes, gpu), ct);
            ApplyResult(result);
            ProgressText = $"Scan finished at {DateTime.Now:HH:mm:ss}.";
        }
        catch (OperationCanceledException)
        {
            ProgressText = "Scan cancelled.";
        }
        catch (RemoteConnectionException ex)
        {
            ErrorMessage = ex.Message;
            ProgressText = "Scan failed.";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Scan failed: {ex.Message}";
            ProgressText = "Scan failed.";
        }
        finally
        {
            IsBusy = false;
            ProgressPercent = 0;
        }
    }

    private void ApplyResult(TriageResult result)
    {
        Result = result;
        _eventVms = result.Events.Concat(result.IgnoredEvents)
            .ToDictionary(e => e, e => new EventViewModel(e)); // TriageEvent uses reference equality
        ShowHarmlessText = $"Show harmless ({result.IgnoredEvents.Count})";
        Tiles = new ObservableCollection<CategoryTileViewModel>(result.Categories.Select(c => new CategoryTileViewModel(c)));
        TopIssuesLine = result.TopIssuesLine;
        Headline = PlainSummary.Headline(result);
        VerdictSentence = PlainSummary.Sentence(result);
        ProblemCards = [
            .. result.Findings.Select(f => new ProblemCardViewModel(f)),
            .. result.Health.Where(h => h.Status is StatusColor.Red or StatusColor.Amber).OrderByDescending(h => h.Status).Select(h => new ProblemCardViewModel(h)),
        ];
        var okChecks = result.Health.Count(h => h.Status == StatusColor.Green);
        var parts = new List<string>
        {
            ProblemCards.Count switch { 0 => "Nothing to fix", 1 => "1 thing to fix", var n => $"{n} things to fix" },
        };
        if (okChecks > 0) parts.Add($"{okChecks} health checks OK");
        parts.Add($"{result.Events.Count} events, {result.Window.Label.ToLowerInvariant()}");
        ShortSummary = string.Join("  \u00b7  ", parts);
        Health = result.Health.Select(h => new HealthItemViewModel(h)).ToList();
        CrashLines = BuildCrashLines(result);
        CrashHeader = result.Crashes is { } cr
            ? $"Crash dumps ({cr.Dumps.Count}) and software changes ({cr.NotableChanges.Count}) in this window"
            : "";
        GpuLines = BuildGpuLines(result);
        GpuHeader = result.Gpu is { } g
            ? "Graphics: " + (g.Adapters.FirstOrDefault(a => a.Vendor == g.PrimaryVendor)?.Name ?? "adapter unknown") +
              $" ({g.GraphicsLiveDumps.Count()} GPU live dump(s), {g.VendorLogs.Count} vendor log/dump file(s) with errors)"
            : "";
        Findings = result.Findings.ToList();
        TimelineLines = result.Timeline
            .Select(t => $"{t.Time:yyyy-MM-dd HH:mm}  {t.Kind,-18} {t.Text}" + (t.Count > 1 ? $"  ({t.CountText})" : ""))
            .ToList();
        TimelineHeader = $"Timeline: {result.Timeline.Count} entries (boots, restarts, crashes, updates, driver and software installs)";
        AppCrashLines = result.AppCrashes.Select(a => $"{a.Text} (last {a.Last:yyyy-MM-dd HH:mm})").ToList();
        AppCrashHeader = $"App crashes and hangs: {result.AppCrashes.Sum(a => a.Total)} in {result.AppCrashes.Count} program(s)";
        OverallStatus = result.OverallStatus;
        SelectedEvent = null;

        var problems = result.LogStatuses
            // A skipped local Security log already has its own banner with the restart button.
            .Where(s => s.Outcome != LogOutcome.Success && !(s.LogName == "Security" && s.Outcome == LogOutcome.Skipped))
            .Select(s => $"{s.LogName} log {TicketSummaryBuilder.Describe(s)}.")
            .Concat(result.LogStatuses.Where(s => s.Outcome == LogOutcome.Success && s.Message is not null)
                .Select(s => $"{s.LogName} log: {s.Message}."))
            .ToList();
        LogWarning = problems.Count > 0 ? string.Join(" ", problems) : null;

        LoadComparison();
        ApplyFilter();
    }

    /// <summary>Lines for the "Crash dumps and software changes" panel; empty hides it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCrashLines))]
    private IReadOnlyList<string> _crashLines = [];

    public bool HasCrashLines => CrashLines.Count > 0;

    [ObservableProperty]
    private string _crashHeader = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTimelineLines))]
    private IReadOnlyList<string> _timelineLines = [];

    public bool HasTimelineLines => TimelineLines.Count > 0;

    [ObservableProperty]
    private string _timelineHeader = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAppCrashLines))]
    private IReadOnlyList<string> _appCrashLines = [];

    public bool HasAppCrashLines => AppCrashLines.Count > 0;

    [ObservableProperty]
    private string _appCrashHeader = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGpuLines))]
    private IReadOnlyList<string> _gpuLines = [];

    public bool HasGpuLines => GpuLines.Count > 0;

    [ObservableProperty]
    private string _gpuHeader = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFindings))]
    private IReadOnlyList<EventTriage.Core.Analysis.Finding> _findings = [];

    public bool HasFindings => Findings.Count > 0;

    private static IReadOnlyList<string> BuildGpuLines(TriageResult result)
    {
        if (result.Gpu is not { } g) return [];
        var lines = new List<string>();
        foreach (var a in g.Adapters) lines.Add("Adapter: " + a.Text);
        foreach (var d in g.LiveDumps)
            lines.Add($"{d.Dump.Time:yyyy-MM-dd HH:mm}  Live dump {d.Dump.StopText}: {d.Dump.Stop.Meaning}  [{d.Component}\\{d.Dump.FileName}]");
        if (g.OlderLiveDumpCount > 0) lines.Add($"{g.OlderLiveDumpCount} older live dump(s) in LiveKernelReports.");
        foreach (var f in g.VendorLogs)
        {
            lines.Add(f.IsDump
                ? $"{f.LastWrite:yyyy-MM-dd HH:mm}  Crash dump {f.Path}"
                : $"{f.LastWrite:yyyy-MM-dd HH:mm}  {f.Path}: {f.ErrorCount} error line(s)");
            foreach (var l in f.Samples.TakeLast(3)) lines.Add("      " + l.Text);
        }
        if (g.VendorLogs.Count == 0 && g.SearchedFolders.Count > 0)
            lines.Add("No errors in AMD/NVIDIA logs written in this window (searched " + string.Join(", ", g.SearchedFolders) + ").");
        foreach (var n in g.Notes) lines.Add("Note: " + n);
        return lines;
    }

    private static IReadOnlyList<string> BuildCrashLines(TriageResult result)
    {
        if (result.Crashes is not { } cr) return [];
        var lines = new List<string>();
        foreach (var d in cr.Dumps.OrderByDescending(d => d.Time))
            lines.Add($"{d.Time:yyyy-MM-dd HH:mm}  Blue screen {d.StopText}: {d.Stop.Meaning}  [{d.FileName}]");
        foreach (var c in cr.NotableChanges)
            lines.Add($"{c.Time:yyyy-MM-dd HH:mm}  {c.Product}: {c.Message}");
        if (cr.StoreAppChangeCount > 0)
            lines.Add($"({cr.StoreAppChangeCount} Microsoft Store app update(s) not shown)");
        foreach (var n in cr.Notes)
            lines.Add("Note: " + n);
        return lines;
    }

    private string BaselinePathFor(TriageResult result) => Baseline.DefaultPath(AppPaths.SettingsDirectory, result.Machine.ComputerName);

    /// <summary>Looks for a saved baseline for the scanned computer and compares.</summary>
    private void LoadComparison()
    {
        Comparison = null;
        if (Result is null) return;
        var path = BaselinePathFor(Result);
        if (!File.Exists(path))
        {
            SinceBaselineOnly = false;
            return;
        }
        try
        {
            Comparison = new BaselineComparison(Baseline.Load(path), Result);
            foreach (var vm in _eventVms.Values) vm.IsNewKind = Comparison.IsNewKind(vm.Model);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            LogWarning = $"Saved baseline couldn't be read ({ex.Message}). Save a new one.";
        }
    }

    [RelayCommand(CanExecute = nameof(CanExport))]
    private void SaveBaseline()
    {
        if (Result is null) return;
        var path = BaselinePathFor(Result);
        try
        {
            Baseline.From(Result).Save(path);
            LoadComparison();
            ApplyFilter();
            ProgressText = $"Baseline saved for {Result.Machine.ComputerName}. Scan again later to see what's happened since.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ui.ShowError("Save baseline", $"Could not save {path}:\n{ex.Message}");
        }
    }

    [RelayCommand]
    private void ClearBaseline()
    {
        if (Result is null) return;
        try
        {
            File.Delete(BaselinePathFor(Result));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ui.ShowError("Clear baseline", ex.Message);
            return;
        }
        foreach (var vm in _eventVms.Values) vm.IsNewKind = false;
        Comparison = null;
        SinceBaselineOnly = false;
        ApplyFilter();
        ProgressText = "Baseline cleared.";
    }

    /// <summary>Rebuilds the visible groups from the current filters, keeping expanded groups expanded.</summary>
    private void ApplyFilter()
    {
        if (Result is null) return;

        var expanded = Groups.Where(g => g.IsExpanded).Select(g => g.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var categories = Tiles.Where(t => t.IsSelected).Select(t => t.Category).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var predicate = BuildPredicate(categories);
        IsFiltered = predicate is not null;

        var list = new List<GroupViewModel>();
        var source = ShowHarmless ? Result.GroupsIncludingIgnored ?? Result.Groups : Result.Groups;
        foreach (var g in source)
        {
            var events = g.Events.Select(e => _eventVms[e]);
            if (predicate is not null) events = events.Where(predicate);
            var visible = events.ToList();
            if (visible.Count == 0) continue;

            list.Add(new GroupViewModel(g, visible, OnEventSelected)
            {
                IsExpanded = expanded.Contains(g.Source) || (IsFiltered && visible.Count <= 50),
            });
        }

        Groups = new ObservableCollection<GroupViewModel>(list);
        EmptyMessage = list.Count > 0 ? null
            : IsFiltered ? "No events match the current filter."
            : "No Critical or Error events in this time window. Nice.";
        var shown = list.Sum(g => g.VisibleCount);
        var hidden = Result.IgnoredEvents.Count > 0 && !ShowHarmless ? $" · {Result.IgnoredEvents.Count:N0} harmless hidden" : "";
        StatusText = $"{shown:N0} of {Result.Events.Count + (ShowHarmless ? Result.IgnoredEvents.Count : 0):N0} events in {list.Count} source(s) · {Result.FlaggedCount:N0} flagged{hidden} · " +
                     $"{Result.Machine.ComputerName} · {Result.Window.Label} · collected {Format.Timestamp(Result.CollectedAt)}";
    }

    /// <summary>Null when no filter is active.</summary>
    private Func<EventViewModel, bool>? BuildPredicate(HashSet<string> categories)
    {
        var terms = (SearchText ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var flaggedOnly = FlaggedOnly;
        var comparison = SinceBaselineOnly ? Comparison : null;
        if (categories.Count == 0 && terms.Length == 0 && !flaggedOnly && comparison is null) return null;

        return e =>
            (!flaggedOnly || e.IsFlagged) &&
            (comparison is null || comparison.IsNew(e.Model)) &&
            (categories.Count == 0 || (e.Category is not null && categories.Contains(e.Category))) &&
            terms.All(e.Matches); // every word must match somewhere
    }

    private void OnEventSelected(EventViewModel e)
    {
        SelectedEvent = e;
        // Only one row selected across all groups.
        foreach (var g in Groups)
            if (g.SelectedEvent is not null && g.SelectedEvent != e) g.SelectedEvent = null;
    }

    [RelayCommand]
    private void ToggleCategory(CategoryTileViewModel? tile)
    {
        if (tile is null) return;
        tile.IsSelected = !tile.IsSelected;
        if (tile.IsSelected) SelectedTab = EventsTab;
        ApplyFilter();
    }

    [RelayCommand]
    private void ClearFilters()
    {
        foreach (var t in Tiles) t.IsSelected = false;
        _searchDebounce?.Cancel();
        SearchText = "";
        FlaggedOnly = false;
        SinceBaselineOnly = false;
        ApplyFilter();
    }

    [RelayCommand]
    private void ExpandAll()
    {
        foreach (var g in Groups) g.IsExpanded = true;
    }

    [RelayCommand]
    private void CollapseAll()
    {
        foreach (var g in Groups) g.IsExpanded = false;
    }

    [RelayCommand]
    private void RestartAsAdmin()
    {
        var args = StartupOptions.ToArgs(ComputerName, SelectedWindow);
        if (ElevationService.TryRestartElevated(args, out var error))
            _ui.Shutdown();
        else if (error is not null)
            _ui.ShowError("Restart as administrator", $"Could not restart elevated: {error}");
    }

    [RelayCommand]
    private void CopyText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        ProgressText = _ui.SetClipboardText(text) ? "Copied to clipboard." : "Clipboard is busy; try again.";
    }

    private bool CanExport() => Result is not null && !IsBusy;

    /// <summary>Plain-text summary for a PSA ticket.</summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private void CopySummary()
    {
        if (Result is null) return;
        var text = TicketSummaryBuilder.Build(Result, comparison: Comparison);
        ProgressText = _ui.SetClipboardText(text)
            ? "Summary copied. Paste it into the ticket."
            : "Clipboard is busy; try again.";
    }

    [RelayCommand(CanExecute = nameof(CanExport))]
    private void ExportCsv()
    {
        if (Result is null) return;
        var path = _ui.PickSaveFile("Export results to CSV", "CSV file (*.csv)|*.csv", DefaultExportName("csv"));
        if (path is null) return;
        Export(() => CsvExporter.Write(Result, path), path, open: false);
    }

    [RelayCommand(CanExecute = nameof(CanExport))]
    private void ExportHtml()
    {
        if (Result is null) return;
        var path = _ui.PickSaveFile("Export HTML report", "HTML report (*.html)|*.html", DefaultExportName("html"));
        if (path is null) return;
        Export(() => HtmlReportBuilder.Write(Result, path), path, open: true);
    }

    private void Export(Action write, string path, bool open)
    {
        try
        {
            write();
            ProgressText = $"Saved {path}";
            if (open) _ui.OpenWithShell(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ui.ShowError("Export failed", $"Could not write {path}:\n{ex.Message}");
        }
    }

    /// <summary>e.g. PC01-EventTriage-20261203-1405.csv</summary>
    private string DefaultExportName(string extension)
    {
        var name = Result?.Machine.ComputerName ?? Environment.MachineName;
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return $"{name}-EventTriage-{DateTime.Now:yyyyMMdd-HHmm}.{extension}";
    }

    /// <summary>Opens the multi-PC window. Double-clicking a computer there scans it here.</summary>
    [RelayCommand]
    private void OpenFleet() =>
        _ui.ShowFleet(new FleetViewModel(() => _analyzer.Engine, _ui, SelectedWindow, computer =>
        {
            if (IsBusy) return;
            ComputerName = computer;
            ScanCommand.Execute(null);
        }));

    [RelayCommand]
    private void OpenRulesFile() => _ui.OpenWithShell(_rulesPath);

    [RelayCommand(CanExecute = nameof(CanReloadRules))]
    private async Task ReloadRulesAsync()
    {
        LoadRules();
        await ScanCommand.ExecuteAsync(null);
    }

    private bool CanReloadRules() => !IsBusy;
}
