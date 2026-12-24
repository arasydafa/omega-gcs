using System.Drawing;
using System.Windows;
using System.Windows.Forms;
using Gcs.Core.Health;
using Omega_Ground_Control_Station.ViewModels;

namespace Omega_Ground_Control_Station.Services;

/// <summary>
/// Keeps the station reachable when the window is minimized or behind another app:
/// show the window, start/end a flight and exit from a tray menu, with a balloon on a
/// new warning/danger alarm. Creation is best-effort; a headless session must still run.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly Window _window;
    private readonly MainViewModel _viewModel;
    private readonly GcsAppServices _services;
    private readonly ContextMenuStrip? _menu;
    private readonly NotifyIcon? _icon;
    private bool _disposed;

    public TrayIconService(Window window, MainViewModel viewModel, GcsAppServices services)
    {
        _window = window;
        _viewModel = viewModel;
        _services = services;

        try
        {
            _menu = new ContextMenuStrip();
            _menu.Items.Add("Show station", null, (_, _) => ShowStation());
            _menu.Items.Add("Start / end flight", null, (_, _) => ToggleFlight());
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add("Exit", null, (_, _) =>
            {
                if (_viewModel.ConfirmExit())
                    System.Windows.Application.Current?.Shutdown();
            });

            _icon = new NotifyIcon
            {
                Icon = SystemIcons.Application,
                Text = "Omega Ground Control Station",
                Visible = true,
                ContextMenuStrip = _menu,
            };
            _icon.DoubleClick += (_, _) => ShowStation();
            _services.Alarms.Changed += OnAlarm;
        }
        catch
        {
            // A headless test runner or locked-down desktop may not allow a tray icon.
            _icon = null;
            _menu = null;
        }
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

    private void OnAlarm(object? sender, AlarmChange change)
    {
        if (_disposed || _icon is null || change.Alarm.Severity == AlarmSeverity.Info)
            return;

        if (change.Kind is not (AlarmChangeKind.Raised or AlarmChangeKind.Updated))
            return;

        _window.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed || _icon is null)
                return;

            _icon.ShowBalloonTip(
                4000,
                "Omega GCS alarm",
                $"{change.Alarm.Title}: {change.Alarm.Message}",
                change.Alarm.Severity == AlarmSeverity.Danger
                    ? ToolTipIcon.Error
                    : ToolTipIcon.Warning);
        });
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _services.Alarms.Changed -= OnAlarm;

        if (_icon is not null)
        {
            _icon.Visible = false;
            _icon.Dispose();
        }

        _menu?.Dispose();
    }
}
