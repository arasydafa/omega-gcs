using System.Windows.Controls;

namespace Omega_Ground_Control_Station.Views;

/// <summary>
/// Settings content (legacy MQTT Setting tab). Pure view: the DataContext is a
/// <see cref="ViewModels.SettingsViewModel"/> supplied by the shell.
/// </summary>
public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();
}
