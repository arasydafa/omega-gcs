using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gcs.Transport.Video;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// Floating MJPEG camera panel over the map: an http stream URL in the left rail, a
/// connect/stop pair, and the live video with its status. The stream itself lives in
/// Gcs.Transport.Video.MjpegClient (services.Camera); this view model only mirrors its
/// state and marshals its background frames onto the UI thread.
///
/// Frame delivery is coalesced: at most one decode is queued at a time and only the
/// newest payload survives, so a fast LAN camera can never flood the dispatcher and the
/// panel always catches up to the latest frame instead of replaying a backlog.
/// </summary>
public sealed partial class CameraViewModel : ObservableObject, IDisposable
{
    private readonly GcsAppServices _services;
    private readonly IAppDialogs _dialogs;

    /// <summary>Newest undecoded frame; null when the pump has drained it.</summary>
    private byte[]? _latest;

    /// <summary>Newest JPEG payload, kept for the snapshot action.</summary>
    private byte[]? _latestJpeg;

    /// <summary>0 = no decode queued, 1 = one is queued (interlocked gate for the pump).</summary>
    private int _pumpQueued;

    public CameraViewModel(GcsAppServices services, IAppDialogs dialogs)
    {
        _services = services;
        _dialogs = dialogs;
        _services.Camera.StateChanged += OnCameraStateChanged;
        _services.Camera.FrameReceived += OnCameraFrame;

        // The footer names the stream the frames come from: the editor before the first
        // connect, the client's URL once one ran (they can differ, e.g. a scripted start).
        ActiveUrl = Url;
        SyncState();
    }

    /// <summary>MJPEG stream address (ESP32-CAM style default; every team changes it).</summary>
    [ObservableProperty]
    private string url = "http://192.168.4.1:81/stream";

    /// <summary>URL the frames on screen came from (shown in the panel footer).</summary>
    [ObservableProperty]
    private string activeUrl = string.Empty;

    /// <summary>Panel visibility over the map; closed from the panel, reopened from the rail.</summary>
    [ObservableProperty]
    private bool isVisible = true;

    /// <summary>Decoded frame shown in the panel (null before the first one).</summary>
    [ObservableProperty]
    private ImageSource? frame;

    /// <summary>Status line: OFF / CONNECTING / LIVE / ERROR - reason.</summary>
    [ObservableProperty]
    private string statusText = "OFF";

    /// <summary>Frames the client delivered on the current connection.</summary>
    [ObservableProperty]
    private long frameCount;

    /// <summary>Resolution of the last decoded frame ("-" until one arrives).</summary>
    [ObservableProperty]
    private string resolution = "-";

    [ObservableProperty]
    private bool isLive;

    [ObservableProperty]
    private bool isConnecting;

    [ObservableProperty]
    private bool isFaulted;

    partial void OnUrlChanged(string value)
    {
        // Until a stream has actually run, the footer follows the editor; after that it
        // keeps naming the last address frames arrived from.
        if (_services.Camera.Url is null)
            ActiveUrl = value;
    }

    [RelayCommand]
    private void Connect()
    {
        // Invalid URL fails synchronously (LastError set, no state change to read), so
        // sync immediately; a valid one raises Connecting itself.
        if (!_services.Camera.Connect(Url))
            SyncState();
    }

    [RelayCommand]
    private void Disconnect() => _services.Camera.Disconnect();

    [RelayCommand]
    private void TogglePanel() => IsVisible = !IsVisible;

    [RelayCommand]
    private void ClosePanel() => IsVisible = false;

    /// <summary>Result line for the last snapshot attempt; null hides the footer note.</summary>
    [ObservableProperty]
    private string? snapshotStatus;

    /// <summary>Writes the newest decoded JPEG to a file chosen by the operator.</summary>
    [RelayCommand]
    private void SaveSnapshot()
    {
        if (_latestJpeg is null)
        {
            SnapshotStatus = "No camera frame to save yet.";
            return;
        }

        string? path = _dialogs.SaveFile(
            "Save camera snapshot",
            "JPEG image (*.jpg)|*.jpg|All files (*.*)|*.*",
            $"camera_{DateTime.Now:yyyyMMdd_HHmmss}.jpg");

        if (path is null)
            return;

        try
        {
            File.WriteAllBytes(path, _latestJpeg);
            SnapshotStatus = $"Saved {Path.GetFileName(path)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SnapshotStatus = $"Snapshot failed: {ex.Message}";
        }
    }

    public void Dispose()
    {
        _services.Camera.StateChanged -= OnCameraStateChanged;
        _services.Camera.FrameReceived -= OnCameraFrame;
        GC.SuppressFinalize(this);
    }

    // ----- stream events (background thread) ------------------------------

    private void OnCameraStateChanged(object? sender, EventArgs e)
        => Application.Current?.Dispatcher.BeginInvoke(SyncState);

    private void OnCameraFrame(object? sender, MjpegFrameEventArgs e)
    {
        _latest = e.Jpeg;
        _latestJpeg = e.Jpeg;

        // One pump on the dispatcher at a time; the re-check after draining closes the
        // race where a frame lands between the drain and the gate clearing.
        if (Interlocked.CompareExchange(ref _pumpQueued, 1, 0) == 0)
            Application.Current?.Dispatcher.BeginInvoke(Pump);
    }

    private void Pump()
    {
        var payload = Interlocked.Exchange(ref _latest, null);
        if (payload is not null)
            Decode(payload);

        Volatile.Write(ref _pumpQueued, 0);

        if (Volatile.Read(ref _latest) is not null
            && Interlocked.CompareExchange(ref _pumpQueued, 1, 0) == 0)
            Application.Current?.Dispatcher.BeginInvoke(Pump);
    }

    private void Decode(byte[] jpeg)
    {
        try
        {
            var bitmap = new BitmapImage();
            using var stream = new MemoryStream(jpeg, writable: false);
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();

            Frame = bitmap;
            Resolution = $"{bitmap.PixelWidth}×{bitmap.PixelHeight}";
        }
        catch
        {
            // A torn frame never takes the panel down; the next one repaints anyway.
        }

        FrameCount = _services.Camera.FrameCount;
    }

    private void SyncState()
    {
        var camera = _services.Camera;
        ActiveUrl = camera.Url ?? ActiveUrl;

        switch (camera.State)
        {
            case MjpegState.Connecting:
                StatusText = "CONNECTING";
                IsConnecting = true;
                IsLive = false;
                IsFaulted = false;
                break;

            case MjpegState.Streaming:
                StatusText = "LIVE";
                IsConnecting = false;
                IsLive = true;
                IsFaulted = false;
                break;

            case MjpegState.Faulted:
                StatusText = $"ERROR — {camera.LastError}";
                IsConnecting = false;
                IsLive = false;
                IsFaulted = true;
                break;

            default:
                // Idle - but a rejected URL leaves its reason behind without ever
                // dialling, so the panel and rail must show it instead of a bare OFF.
                var reason = camera.LastError;
                StatusText = reason is null ? "OFF" : $"ERROR — {reason}";
                IsConnecting = false;
                IsLive = false;
                IsFaulted = reason is not null;
                break;
        }

        FrameCount = camera.FrameCount;
    }
}
