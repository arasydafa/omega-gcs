using System.Windows;
using Omega_Ground_Control_Station.Services;
using Omega_Ground_Control_Station.ViewModels;

namespace Omega_Ground_Control_Station;

/// <summary>
/// Shell window. All wiring happens in <see cref="App"/> (composition root); this file
/// only adapts chrome and viewport state - no serial, parse or flight logic.
/// </summary>
public partial class MainWindow : Window
{
    private readonly bool _dark;
    private GlobalHotkeys? _hotkeys;

    public MainWindow()
        : this(false)
    {
    }

    public MainWindow(bool dark)
    {
        _dark = dark;
        InitializeComponent();
        Loaded += (_, _) => ApplyViewport(ActualWidth);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        DwmTitleBar.Apply(this, _dark);

        if (DataContext is MainViewModel viewModel)
            _hotkeys = new GlobalHotkeys(this, viewModel);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (DataContext is MainViewModel viewModel && !viewModel.ConfirmExit())
            e.Cancel = true;

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _hotkeys?.Dispose();
        _hotkeys = null;
        base.OnClosed(e);
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e) => ApplyViewport(e.NewSize.Width);

    private void ApplyViewport(double width)
    {
        if (DataContext is MainViewModel viewModel)
            viewModel.SetViewport(width);
    }
}
