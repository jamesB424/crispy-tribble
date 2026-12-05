using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EventTriage.App.Services;
using EventTriage.Collection;
using EventTriage.Core.Analysis;
using EventTriage.Core.Export;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.App.ViewModels;

/// <summary>One row in the multi-PC table.</summary>
public sealed class FleetRowViewModel(FleetRow row)
{
    public FleetRow Row { get; } = row;
    public string Computer => Row.Computer;
    public string StatusWord => Row.StatusWord;
    /// <summary>Failed scans show grey: the stripe style treats Green as the default, so map them separately.</summary>
    public StatusColor? Status => Row.Status;
    public bool Failed => Row.Failed;
    public string Headline => Row.Headline;
    public string Uptime => Row.Result?.Machine.Uptime is TimeSpan u ? Format.Duration(u) : "";
    public string FindingsText => Row.Result is null ? "" : $"{Row.RedFindings} red, {Row.AmberFindings} amber";
}

public enum FleetSort { WorstFirst, Computer, LongestUptime, MostFindings }

public enum FleetShow { All, Problems, RedOnly, Failed }

/// <summary>Scans a list of computers (typed, pasted, or from an AD group) and shows one red/amber/green table.</summary>
public sealed partial class FleetViewModel : ObservableObject
{
    private readonly Func<RuleEngine> _engine;
    private readonly IUiServices _ui;
    private readonly Action<string> _openComputer;
    private readonly UserSettings? _settings;
    private readonly Func<ReportBranding?>? _branding;

    public FleetViewModel(Func<RuleEngine> engine, IUiServices ui, TimeWindow window, Action<string> openComputer,
        UserSettings? settings = null, Func<ReportBranding?>? branding = null)
    {
        _engine = engine;
        _ui = ui;
        _openComputer = openComputer;
        _settings = settings;
        _branding = branding;
        SelectedWindow = window;
        SavedLists = new ObservableCollection<string>((settings?.FleetLists ?? []).Keys.Order(StringComparer.OrdinalIgnoreCase));
    }

    // ---- Saved computer lists ----

    /// <summary>Names of saved lists ("Head office", "Servers"...), kept in settings.json.</summary>
    public ObservableCollection<string> SavedLists { get; }

    public bool HasSavedLists => SavedLists.Count > 0;

    [ObservableProperty]
    private string? _selectedList;

    /// <summary>Name for Save list; filled in when a saved list is loaded.</summary>
    [ObservableProperty]
    private string _listName = "";

    partial void OnSelectedListChanged(string? value)
    {
        if (value is null || _settings?.FleetLists?.TryGetValue(value, out var names) != true) return;
        ComputersText = string.Join(Environment.NewLine, names!);
        ListName = value;
        StatusText = $"Loaded '{value}' ({names!.Count} computer(s)).";
    }

    [RelayCommand]
    private void SaveList()
    {
        if (_settings is null) return;
        var name = ListName.Trim();
        var names = FleetReport.ParseComputerList(ComputersText);
        if (name.Length == 0) { StatusText = "Type a name for the list first."; return; }
        if (names.Count == 0) { StatusText = "Add some computer names first."; return; }
        _settings.FleetLists ??= new(StringComparer.OrdinalIgnoreCase);
        _settings.FleetLists[name] = [.. names];
        _settings.Save();
        if (!SavedLists.Contains(name, StringComparer.OrdinalIgnoreCase)) SavedLists.Add(name);
        OnPropertyChanged(nameof(HasSavedLists));
        SelectedList = SavedLists.First(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
        StatusText = $"Saved '{name}' ({names.Count} computer(s)).";
    }

    [RelayCommand]
    private void DeleteList()
    {
        if (_settings?.FleetLists is null || SelectedList is not { } name) return;
        _settings.FleetLists.Remove(name);
        _settings.Save();
        SavedLists.Remove(name);
        SelectedList = null;
        OnPropertyChanged(nameof(HasSavedLists));
        StatusText = $"Deleted '{name}'.";
    }

    // ---- Sort and filter the table ----

    public IReadOnlyList<KeyValuePair<FleetSort, string>> SortChoices { get; } =
    [
        new(FleetSort.WorstFirst, "Worst first"),
        new(FleetSort.Computer, "Computer name"),
        new(FleetSort.LongestUptime, "Longest uptime"),
        new(FleetSort.MostFindings, "Most findings"),
    ];

    public IReadOnlyList<KeyValuePair<FleetShow, string>> ShowChoices { get; } =
    [
        new(FleetShow.All, "All computers"),
        new(FleetShow.Problems, "Red, amber or failed"),
        new(FleetShow.RedOnly, "Red only"),
        new(FleetShow.Failed, "Couldn't scan"),
    ];

    [ObservableProperty]
    private FleetSort _sortBy = FleetSort.WorstFirst;

    [ObservableProperty]
    private FleetShow _show = FleetShow.All;

    [ObservableProperty]
    private string _filterText = "";

    partial void OnSortByChanged(FleetSort value) => RebuildRows();
    partial void OnShowChanged(FleetShow value) => RebuildRows();
    partial void OnFilterTextChanged(string value) => RebuildRows();

    public static IEnumerable<FleetRow> SortAndFilter(IEnumerable<FleetRow> rows, FleetSort sort, FleetShow show, string? text)
    {
        var filtered = rows.Where(r => show switch
        {
            FleetShow.Problems => r.Failed || r.Status is StatusColor.Red or StatusColor.Amber,
            FleetShow.RedOnly => !r.Failed && r.Status == StatusColor.Red,
            FleetShow.Failed => r.Failed,
            _ => true,
        });
        if (!string.IsNullOrWhiteSpace(text))
        {
            var t = text.Trim();
            filtered = filtered.Where(r => r.Computer.Contains(t, StringComparison.OrdinalIgnoreCase) || r.Headline.Contains(t, StringComparison.OrdinalIgnoreCase));
        }
        return sort switch
        {
            FleetSort.Computer => (IEnumerable<FleetRow>)filtered.OrderBy(r => r.Computer, StringComparer.OrdinalIgnoreCase),
            FleetSort.LongestUptime => filtered.OrderByDescending(r => r.Result?.Machine.Uptime ?? TimeSpan.MinValue),
            FleetSort.MostFindings => filtered.OrderByDescending(r => r.RedFindings * 100 + r.AmberFindings).ThenBy(r => r.Computer, StringComparer.OrdinalIgnoreCase),
            _ => FleetReport.Sort(filtered.ToList()),
        };
    }

    private void RebuildRows()
    {
        if (IsBusy || _lastRows.Count == 0) return;
        Rows.Clear();
        foreach (var r in SortAndFilter(_lastRows, SortBy, Show, FilterText)) Rows.Add(new FleetRowViewModel(r));
        var hidden = _lastRows.Count - Rows.Count;
        StatusText = FleetReport.Counts(_lastRows) + (hidden > 0 ? $" ({hidden} hidden by the filter)" : "") + ". Double-click a computer to open it.";
    }

    public IReadOnlyList<TimeWindow> TimeWindows => TimeWindow.FleetChoices;

    [ObservableProperty]
    private TimeWindow _selectedWindow;

    /// <summary>One computer per line, or separated by commas.</summary>
    [ObservableProperty]
    private string _computersText = "";

    [ObservableProperty]
    private string _adGroup = "";

    [ObservableProperty]
    private bool _skipHealth;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveHtmlCommand), nameof(SaveCsvCommand), nameof(LoadGroupCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusText = "Type or paste computer names, or load them from an AD group, then Scan.";

    public ObservableCollection<FleetRowViewModel> Rows { get; } = [];

    [ObservableProperty]
    private FleetRowViewModel? _selectedRow;

    private IReadOnlyList<FleetRow> _lastRows = [];
    private DateTime _lastAt;

    private bool NotBusy() => !IsBusy;

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task LoadGroupAsync()
    {
        if (string.IsNullOrWhiteSpace(AdGroup)) return;
        IsBusy = true;
        StatusText = $"Reading AD group '{AdGroup.Trim()}'...";
        try
        {
            var group = AdGroup.Trim();
            var names = await Task.Run(() => AdDirectory.ComputersInGroup(group));
            var existing = FleetReport.ParseComputerList(ComputersText);
            ComputersText = string.Join(Environment.NewLine, existing.Concat(names).Distinct(StringComparer.OrdinalIgnoreCase));
            StatusText = $"Added {names.Count} computer(s) from '{group}'.";
        }
        catch (AdLookupException ex)
        {
            StatusText = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task ScanAsync(CancellationToken ct)
    {
        var names = FleetReport.ParseComputerList(ComputersText);
        if (names.Count == 0)
        {
            StatusText = "Add at least one computer name first.";
            return;
        }
        IsBusy = true;
        Rows.Clear();
        var finished = 0;
        StatusText = $"Scanning {names.Count} computer(s), {FleetScanner.DefaultParallel} at a time...";
        try
        {
            var context = SynchronizationContext.Current;
            var rows = await FleetScanner.ScanAsync(_engine(), names, SelectedWindow, SkipHealth, FleetScanner.DefaultParallel, row =>
            {
                void Add()
                {
                    finished++;
                    Rows.Add(new FleetRowViewModel(row));
                    StatusText = $"Scanned {finished} of {names.Count}...";
                }
                if (context is null) Add(); else context.Post(_ => Add(), null);
            }, ct);
            _lastRows = rows;
            _lastAt = DateTime.Now;
            IsBusy = false;
            RebuildRows();
        }
        catch (OperationCanceledException)
        {
            StatusText = "Cancelled.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanSave() => !IsBusy && _lastRows.Count > 0;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void SaveHtml() => Save("HTML report (*.html)|*.html", "html", () => FleetReport.Html(_lastRows, SelectedWindow, _lastAt, branding: _branding?.Invoke()), open: true);

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void SaveCsv() => Save("CSV file (*.csv)|*.csv", "csv", () => FleetReport.Csv(_lastRows), open: false);

    private void Save(string filter, string extension, Func<string> build, bool open)
    {
        var path = _ui.PickSaveFile("Save multi-PC results", filter, $"EventTriage-fleet-{DateTime.Now:yyyyMMdd-HHmm}.{extension}");
        if (path is null) return;
        try
        {
            File.WriteAllText(path, build(), new System.Text.UTF8Encoding(extension == "csv"));
            StatusText = $"Saved {path}";
            if (open) _ui.OpenWithShell(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ui.ShowError("Save failed", $"Could not write {path}:\n{ex.Message}");
        }
    }

    [RelayCommand]
    private void Open(FleetRowViewModel? row)
    {
        row ??= SelectedRow;
        if (row is not null) _openComputer(row.Computer);
    }

    partial void OnIsBusyChanged(bool value)
    {
        SaveHtmlCommand.NotifyCanExecuteChanged();
        SaveCsvCommand.NotifyCanExecuteChanged();
    }
}
