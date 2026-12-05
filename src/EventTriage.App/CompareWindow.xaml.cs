using System.Windows;
using EventTriage.App.Services;

namespace EventTriage.App;

public partial class CompareWindow : Window
{
    public CompareWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this, ThemeManager.IsDark);
        Loaded += (_, _) => OtherBox.Focus();
    }
}
