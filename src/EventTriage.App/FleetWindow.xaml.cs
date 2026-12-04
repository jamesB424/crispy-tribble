using System.Windows;
using System.Windows.Input;
using EventTriage.App.Services;
using EventTriage.App.ViewModels;

namespace EventTriage.App;

public partial class FleetWindow : Window
{
    public FleetWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this, ThemeManager.IsDark);
    }

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is FleetViewModel vm && RowsList.SelectedItem is FleetRowViewModel row)
            vm.OpenCommand.Execute(row);
    }
}
