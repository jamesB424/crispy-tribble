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

/// <summary>Scans a list of computers (typed, pasted, or from an AD group) and shows one red/amber/green table.</summary>
public sealed partial class FleetViewModel : ObservableObject
{
    private readonly Func<RuleEngine> _engine;
    private readonly IUiServices _ui;
    private readonly Action<string> _openComputer;

    public FleetViewModel(Func<RuleEngine> engine, IUiServices ui, TimeWindow window, Action<string> openComputer)
    {
        _engine = engine;
        _ui = ui;
        _openComputer = openComputer;
        SelectedWindow = window;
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
            Rows.Clear();
            foreach (var r in FleetReport.Sort(rows)) Rows.Add(new FleetRowViewModel(r));
            StatusText = FleetReport.Counts(rows) + ". Double-click a computer to open it.";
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
    private void SaveHtml() => Save("HTML report (*.html)|*.html", "html", () => FleetReport.Html(_lastRows, SelectedWindow, _lastAt), open: true);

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
