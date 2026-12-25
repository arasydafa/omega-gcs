using System.Windows.Controls;

namespace Omega_Ground_Control_Station.Views;

/// <summary>
/// Settings content (Config workspace). Pure view: the DataContext is a
/// <see cref="ViewModels.SettingsViewModel"/> supplied by the shell.
/// </summary>
public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();

    private void OnBrowseOfflineMap(object sender, System.Windows.RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose an offline map",
            Filter = "MBTiles (*.mbtiles)|*.mbtiles|All files (*.*)|*.*",
        };

        if (dialog.ShowDialog() == true && DataContext is ViewModels.SettingsViewModel settings)
            settings.OfflineMapPath = dialog.FileName;
    }
}
