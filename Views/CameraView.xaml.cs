using System.Windows.Controls;

namespace Omega_Ground_Control_Station.Views;

/// <summary>
/// Docked camera card (bottom-right of the Operate workspace). Pure view shell -
/// every state, frame and command lives in <see cref="ViewModels.CameraViewModel"/>;
/// the code-behind has nothing left to do since the panel stopped floating.
/// </summary>
public partial class CameraView : UserControl
{
    public CameraView()
    {
        InitializeComponent();
    }
}
