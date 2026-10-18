using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Omega_Ground_Control_Station.ViewModels;

namespace Omega_Ground_Control_Station.Services;

/// <summary>
/// Host for the map card's GLOBE stage: runs the WebView2 control on a local virtual
/// host (Web/Globe + vendored CesiumJS, never a CDN) and keeps a one-way data bridge to
/// <see cref="MapViewModel"/> - trail and fixes flow to the page as postMessage JSON,
/// and the only thing that ever comes back is the initial "ready" handshake, after which
/// the host ships a full snapshot so ordering can never strand the page.
///
/// <para>
/// Lifecycle: constructed with the card on Loaded, started lazily on the first switch to
/// <see cref="MapStage.Globe"/>, disposed with the card (the controller is reused across
/// loads because the page is always re-navigated, so "ready" fires exactly once per
/// start). Trail events arrive on the frame thread and properties on the UI thread; every
/// outbound message is queued onto the dispatcher here - nothing touches WebView2 off it.
/// </para>
/// </summary>
public sealed class GlobeHost : IDisposable
{
    /// <summary>Virtual-host URL of the page; path maps straight into Web/Globe.</summary>
    public const string PageUrl = "https://omega.gcs/index.html";

    private readonly WebView2 _view;
    private readonly MapViewModel _map;
    private readonly Dispatcher _dispatcher;

    private CoreWebView2? _core;
    private bool _started;
    private bool _disposed;

    /// <summary>(status text, page answered) - the card calls MapViewModel.SetGlobeState with it.</summary>
    public event Action<string, bool>? StateChanged;

    public GlobeHost(WebView2 view, MapViewModel map)
    {
        _view = view;
        _map = map;
        _dispatcher = view.Dispatcher;

        _map.PropertyChanged += OnMapPropertyChanged;
        _map.TrailAppended += OnTrailAppended;
        _map.TrailTrimmed += OnTrailTrimmed;
        _map.TrailCleared += OnTrailCleared;
        _map.ContainerFixChanged += OnContainerFixChanged;

        // Coming back to the card already on the globe stage: start straight away so
        // the user never stares at the boot overlay of a host that waits for a click.
        if (map.Stage == MapStage.Globe)
            Start();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _map.PropertyChanged -= OnMapPropertyChanged;
        _map.TrailAppended -= OnTrailAppended;
        _map.TrailTrimmed -= OnTrailTrimmed;
        _map.TrailCleared -= OnTrailCleared;
        _map.ContainerFixChanged -= OnContainerFixChanged;
        _view.Loaded -= OnViewLoaded;
        StateChanged = null;

        CoreWebView2? core = _core;
        _core = null;
        if (core is not null)
        {
            core.WebMessageReceived -= OnWebMessage;

            // Drop the page (Cesium and the renderer go with it) but keep the
            // controller warm for the next attach; a fresh Navigate on every start
            // makes "ready" fire exactly once per boot.
            _dispatcher.InvokeAsync(() =>
            {
                try
                {
                    core.Navigate("about:blank");
                }
                catch
                {
                    // The control can already be detached mid-teardown.
                }
            });
        }
    }

    // ----- lifecycle ---------------------------------------------------------

    private void Start()
    {
        if (_started || _disposed)
            return;

        _started = true;
        Report("Starting the 3D map...", false);

        // The WebView2 HWND only exists once the control is in a loaded visual tree
        // (sibling Loaded handlers on this card fire before it); queue on Loaded when
        // the stage was already globe at construction time.
        if (_view.IsLoaded)
        {
            _ = InitAsync();
        }
        else
        {
            _view.Loaded += OnViewLoaded;
        }
    }

    private void OnViewLoaded(object sender, RoutedEventArgs e)
    {
        _view.Loaded -= OnViewLoaded;
        if (!_disposed)
            _ = InitAsync();
    }

    private async Task InitAsync()
    {
        try
        {
            string userData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OmegaGCS", "WebView2");
            CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null, userDataFolder: userData, options: null);

            await _view.EnsureCoreWebView2Async(env);
            if (_disposed)
                return;

            CoreWebView2 core = _view.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsStatusBarEnabled = false;

            string root = Path.Combine(AppContext.BaseDirectory, "Web", "Globe");
            if (!Directory.Exists(root))
            {
                Report("3D map files are missing (Web/Globe).", false);
                return;
            }

            core.SetVirtualHostNameToFolderMapping(
                "omega.gcs", root, CoreWebView2HostResourceAccessKind.DenyCors);
            core.WebMessageReceived += OnWebMessage;

            _core = core;
            Report("Loading the 3D map...", false);
            core.Navigate(ThemePageUrl());
        }
        catch (Exception ex)
        {
            Report($"3D map unavailable - {FirstLine(ex.Message)}", false);
        }
    }

    /// <summary>
    /// The page boots into the palette the station applied at start: the appearance
    /// setting changes only on restart, so one query parameter at navigation is the
    /// whole handshake - no runtime restyle has to cross the bridge.
    /// </summary>
    private static string ThemePageUrl()
    {
        string theme = Application.Current is App app ? app.AppliedTheme : "light";
        return theme == "dark" ? PageUrl + "?theme=dark" : PageUrl;
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(e.WebMessageAsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("type", out JsonElement type))
            {
                return;
            }

            switch (type.GetString())
            {
                case "ready":
                    Report("3D map live", true);
                    SendSync();
                    break;

                // The page fell back to (or recovered from) its vendored offline
                // imagery - mirror it in the status line without touching readiness.
                case "imagery" when doc.RootElement.TryGetProperty("mode", out JsonElement mode):
                    Report(mode.GetString() == "offline"
                        ? "3D map live - offline world imagery"
                        : "3D map live", true);
                    break;

                default:
                    break;
            }
        }
        catch
        {
            // The bridge speaks a handful of words back; anything else is noise.
        }
    }

    private void Report(string status, bool ready)
    {
        if (_disposed)
            return;

        _dispatcher.InvokeAsync(() => StateChanged?.Invoke(status, ready));
    }

    // ----- view model -> page ------------------------------------------------

    private void OnMapPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MapViewModel.Stage))
        {
            if (_map.Stage == MapStage.Globe)
                Start();
        }
        else if (e.PropertyName == nameof(MapViewModel.TrailVisible))
        {
            Post(new { type = "trailVisible", value = _map.TrailVisible });
        }
        else if (e.PropertyName == nameof(MapViewModel.GlobeOfflineImagery))
        {
            Post(new { type = "offline", value = _map.GlobeOfflineImagery });
        }
    }

    private void OnTrailAppended(object? sender, TrailPoint point)
        => Post(new
        {
            type = "append",
            points = new[] { new[] { Num(point.Latitude), Num(point.Longitude), Num(point.Altitude) } },
        });

    private void OnTrailTrimmed(object? sender, int dropped)
        => Post(new { type = "trim", count = dropped });

    private void OnTrailCleared(object? sender, EventArgs e)
        => Post(new { type = "clear" });

    private void OnContainerFixChanged(object? sender, EventArgs e)
        => Post(new { type = "fix", fix = Fix(), gcs = Gcs() });

    /// <summary>
    /// Full snapshot for the ready handshake. Dropped pre-ready messages are safe by
    /// construction: the snapshot is taken after "ready" arrives, so anything newer
    /// arrives as its own message after this one.
    /// </summary>
    private void SendSync()
    {
        TrailPoint[] trail = _map.SnapshotTrail();
        var points = new double[trail.Length][];
        for (int i = 0; i < trail.Length; i++)
            points[i] = new[] { Num(trail[i].Latitude), Num(trail[i].Longitude), Num(trail[i].Altitude) };

        Post(new { type = "sync", trail = points, fix = Fix(), gcs = Gcs(), trailVisible = _map.TrailVisible, offline = _map.GlobeOfflineImagery });
    }

    private double[]? Fix()
        => _map.HasContainerFix
            ? new[] { Num(_map.ContainerLatitude), Num(_map.ContainerLongitude), Num(_map.ContainerAltitude) }
            : null;

    private double[]? Gcs()
        => _map.LocationOk
            ? new[] { Num(_map.GcsLatitude), Num(_map.GcsLongitude) }
            : null;

    private void Post(object payload)
    {
        if (_disposed)
            return;

        _dispatcher.InvokeAsync(() =>
        {
            if (_disposed || _core is null)
                return;

            // Not ready yet: the page has no listener, and the ready snapshot covers
            // everything that happened before it.
            _core.PostWebMessageAsJson(JsonSerializer.Serialize(payload, payload.GetType()));
        });
    }

    /// <summary>Wire values must stay finite JSON: a NaN altitude would throw mid-frame.</summary>
    private static double Num(double value) => double.IsFinite(value) ? value : 0.0;

    private static string FirstLine(string text)
    {
        int cut = text.IndexOfAny(new[] { '\r', '\n' });
        return (cut < 0 ? text : text[..cut]).Trim();
    }
}
