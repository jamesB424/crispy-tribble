using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EventTriage.App.Services;
using EventTriage.Collection;
using EventTriage.Core.Analysis;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.App.ViewModels;

public sealed record CompareSection(string Name, IReadOnlyList<CompareRow> Rows);

/// <summary>
/// Side by side: the PC in the main window (left) and another PC or saved log (right), scanned over the same window.
/// </summary>
public sealed partial class CompareViewModel : ObservableObject
{
    private readonly Func<RuleEngine> _engine;
    private readonly IUiServices _ui;

    public CompareViewModel(TriageResult left, Func<RuleEngine> engine, IUiServices ui, IEnumerable<string> recentComputers)
    {
        Left = left;
        _engine = engine;
        _ui = ui;
        RecentComputers = recentComputers.Where(c => !string.Equals(c, left.Machine.ComputerName, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public TriageResult Left { get; }
    public string LeftName => Left.Machine.ComputerName;
    public string WindowText => Left.Window.Label;
    public IReadOnlyList<string> RecentComputers { get; }

    [ObservableProperty]
    private string _computerName = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CopyCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusText = "Type the other computer's name and press Compare.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasComparison), nameof(RightName))]
    [NotifyCanExecuteChangedFor(nameof(CopyCommand))]
    private PcComparison? _comparison;

    public bool HasComparison => Comparison is not null;
    public string RightName => Comparison?.RightName ?? "Other PC";

    [ObservableProperty]
    private bool _differencesOnly = true;

    [ObservableProperty]
    private IReadOnlyList<CompareSection> _sections = [];

    partial void OnDifferencesOnlyChanged(bool value) => BuildSections();

    private void BuildSections()
    {
        if (Comparison is null) { Sections = []; return; }
        Sections = Comparison.Rows
            .Where(r => !DifferencesOnly || r.Differs || r.Section == PcComparison.Overall)
            .GroupBy(r => r.Section)
            .Select(g => new CompareSection(g.Key, g.ToList()))
            .ToList();
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task CompareAsync(CancellationToken ct)
    {
        var name = ComputerName.Trim();
        if (name.Length == 0) { StatusText = "Type a computer name first."; return; }
        await RunAsync(new ScanRequest { ComputerName = name, Window = Left.Window.IsFromFile ? TimeWindow.OneDay : Left.Window }, name, ct);
    }

    [RelayCommand]
    private async Task OpenFilesAsync()
    {
        var files = _ui.PickOpenFiles("Open saved event logs to compare", "Event log files (*.evtx)|*.evtx");
        if (files is null || files.Count == 0) return;
        await RunAsync(new ScanRequest { Files = files }, string.Join(", ", files.Select(System.IO.Path.GetFileName)), CancellationToken.None);
    }

    private async Task RunAsync(ScanRequest request, string what, CancellationToken ct)
    {
        IsBusy = true;
        StatusText = $"Scanning {what}...";
        try
        {
            var right = await Scanner.ScanAsync(_engine(), request, null, ct);
            Comparison = new PcComparison(Left, right);
            BuildSections();
            StatusText = Comparison.Headline;
        }
        catch (OperationCanceledException)
        {
            StatusText = "Cancelled.";
        }
        catch (RemoteConnectionException ex)
        {
            StatusText = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText = $"Scan failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task PickAsync(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || IsBusy) return;
        ComputerName = name;
        await CompareCommand.ExecuteAsync(null);
    }

    private bool CanCopy() => Comparison is not null && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanCopy))]
    private void Copy()
    {
        if (Comparison is null) return;
        StatusText = _ui.SetClipboardText(Comparison.ToText()) ? "Comparison copied. Paste it into the ticket." : "Clipboard is busy; try again.";
    }

    /// <summary>For tests: compare with a result scanned elsewhere.</summary>
    public void CompareWith(TriageResult right)
    {
        Comparison = new PcComparison(Left, right);
        BuildSections();
        StatusText = Comparison.Headline;
    }
}
