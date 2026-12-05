using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Omega_Ground_Control_Station.ViewModels;

namespace Omega_Ground_Control_Station.Services;

/// <summary>
/// Station-wide shortcuts: Ctrl+Alt+O brings the window forward and Ctrl+Alt+F
/// starts/ends the flight through the same preflight command as the button.
/// Registration is best-effort; another app may already own a chord.
/// </summary>
public sealed class GlobalHotkeys : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const int ShowStationId = 0x4F01;
    private const int ToggleFlightId = 0x4F02;

    private readonly Window _window;
    private readonly MainViewModel _viewModel;
    private readonly HwndSource? _source;
    private readonly HwndSourceHook? _hook;
    private readonly IntPtr _handle;
    private bool _disposed;

    public GlobalHotkeys(Window window, MainViewModel viewModel)
    {
        _window = window;
        _viewModel = viewModel;

        _handle = new WindowInteropHelper(window).Handle;
        if (_handle == IntPtr.Zero)
            return;

        _source = HwndSource.FromHwnd(_handle);
        if (_source is null)
            return;

        _hook = WndProc;
        _source.AddHook(_hook);
        _ = RegisterHotKey(_handle, ShowStationId, ModControl | ModAlt, 0x4F); // O
        _ = RegisterHotKey(_handle, ToggleFlightId, ModControl | ModAlt, 0x46); // F
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmHotkey || _disposed)
            return IntPtr.Zero;

        switch (wParam.ToInt32())
        {
            case ShowStationId:
                ShowStation();
                handled = true;
                break;
            case ToggleFlightId:
                ToggleFlight();
                handled = true;
                break;
        }

        return IntPtr.Zero;
    }

    private void ShowStation()
    {
        if (_window.WindowState == WindowState.Minimized)
            _window.WindowState = WindowState.Normal;

        if (!_window.IsVisible)
            _window.Show();

        _window.Activate();
    }

    private void ToggleFlight()
    {
        if (_viewModel.Preflight.ToggleFlightCommand.CanExecute(null))
            _viewModel.Preflight.ToggleFlightCommand.Execute(null);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        if (_handle != IntPtr.Zero)
        {
            _ = UnregisterHotKey(_handle, ShowStationId);
            _ = UnregisterHotKey(_handle, ToggleFlightId);
        }

        if (_source is not null && _hook is not null)
            _source.RemoveHook(_hook);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
