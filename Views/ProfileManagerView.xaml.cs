using System.Windows.Controls;

namespace Omega_Ground_Control_Station.Views;

/// <summary>
/// Mission profile picker + structured editor (Config workspace, left column).
/// All state and commands live in <see cref="ViewModels.ProfileManagerViewModel"/>;
/// this code-behind only initializes the component, per the no-logic-in-code-behind rule.
/// </summary>
public partial class ProfileManagerView : UserControl
{
    public ProfileManagerView() => InitializeComponent();
}
