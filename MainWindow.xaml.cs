using System.Windows;

namespace Omega_Ground_Control_Station;

/// <summary>
/// Shell window. All wiring happens in <see cref="App"/> (composition root); this file
/// only calls InitializeComponent - no serial, parse or state logic in code-behind.
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow() => InitializeComponent();
}
