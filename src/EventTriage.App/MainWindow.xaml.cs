using System.Windows;
using System.Windows.Input;
using EventTriage.App.Services;

namespace EventTriage.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this, ThemeManager.IsDark);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // Ctrl+F jumps to the search box (focus is view-only, so it lives in code-behind).
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }
}
