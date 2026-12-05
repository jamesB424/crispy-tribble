using System.Windows;
using EventTriage.App.Services;

namespace EventTriage.App;

public partial class FlagRuleWindow : Window
{
    public FlagRuleWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this, ThemeManager.IsDark);
        Loaded += (_, _) => CategoryBox.Focus();
    }

    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
}
