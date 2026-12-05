using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EventTriage.App.Services;
using EventTriage.App.ViewModels;

namespace EventTriage.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this, ThemeManager.IsDark);
        // The view model arrives before Show, so the saved position applies before the window appears.
        DataContextChanged += (_, _) => { if (!IsLoaded) RestorePlacement(); };
        Closing += (_, _) => SavePlacement();
    }

    /// <summary>Opens where it was last time, if that spot is still on a screen.</summary>
    private void RestorePlacement()
    {
        if (ViewModel?.SavedPlacement is not { } p) return;
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var width = Math.Max(MinWidth, Math.Min(p.Width, screen.Width));
        var height = Math.Max(MinHeight, Math.Min(p.Height, screen.Height));
        // At least the title bar's top-left area must be visible, or we fall back to centred.
        if (!screen.IntersectsWith(new Rect(p.Left, p.Top, Math.Min(width, 200), 40))) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = p.Left;
        Top = p.Top;
        Width = width;
        Height = height;
        if (p.Maximized) WindowState = WindowState.Maximized;
    }

    private void SavePlacement()
    {
        if (ViewModel is not { } vm) return;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (bounds.IsEmpty || double.IsInfinity(bounds.Width)) return;
        vm.SavePlacement(bounds.Left, bounds.Top, bounds.Width, bounds.Height, WindowState == WindowState.Maximized);
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // Ctrl+F jumps to the search box (focus is view-only, so it lives in code-behind).
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ViewModel?.ShowEventsTab();
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        // Alt+Down in the Computer box opens the recent computers.
        else if (e.SystemKey == Key.Down && Keyboard.Modifiers == ModifierKeys.Alt && ComputerBox.IsKeyboardFocusWithin)
        {
            OnRecentClick(RecentButton, e);
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    /// <summary>Drop-down buttons: open the button's own menu underneath it.</summary>
    private void OnDropDownClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>Recent computers: rebuilt each time so it reflects the latest scans.</summary>
    private void OnRecentClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || RecentButton.ContextMenu is not { } menu) return;
        menu.Items.Clear();
        menu.Items.Add(new MenuItem { Header = "This computer", Command = vm.ScanThisComputerCommand });
        if (vm.RecentComputers.Count > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var name in vm.RecentComputers)
                menu.Items.Add(new MenuItem { Header = name, Command = vm.PickRecentCommand, CommandParameter = name });
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = "Clear the list", Command = vm.ClearRecentCommand });
        }
        OnDropDownClick(RecentButton, e);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = EvtxFiles(e).Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        var files = EvtxFiles(e);
        if (files.Count > 0 && ViewModel is { } vm) await vm.OpenFilesAsync(files);
    }

    private static IReadOnlyList<string> EvtxFiles(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] paths
            ? paths.Where(p => string.Equals(Path.GetExtension(p), ".evtx", StringComparison.OrdinalIgnoreCase)).ToList()
            : [];
}
