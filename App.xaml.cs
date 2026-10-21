using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Gcs.Core.Profile;
using Omega_Ground_Control_Station.Services;
using Omega_Ground_Control_Station.ViewModels;

namespace Omega_Ground_Control_Station;

/// <summary>
/// Application bootstrap - the only place where the composition root and the shell meet.
/// No StartupUri: services and the root view model are created here, handed to the window
/// as DataContext, and torn down when the app exits.
/// </summary>
public partial class App : Application
{
    private GcsAppServices? _services;
    private MainViewModel? _viewModel;

    /// <summary>TEMP DIAGNOSTIC: MJPEG server backing OMEGA_SELFTEST_CAM (lives for the process).</summary>
    private static SelfTestCameraServer? _selfTestCamera;

    static App()
    {
        // Runs before InitializeComponent() parses App.xaml, so the theme's
        // "./Assets/Fonts/#..." family sources resolve against the output folder even
        // when the process was started from somewhere else (shortcut, file association).
        try
        {
            Directory.SetCurrentDirectory(AppContext.BaseDirectory);
        }
        catch
        {
            // Best effort: the default working directory still has the assets next to the exe.
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Trace("1 on-startup");

        try
        {
            // TEMP DIAGNOSTIC: profile-picker proof state - seed the 3-payload demo
            // profile or reset a previous proof run. Runs before the services are built
            // so both the catalog and the startup resolution see the intended state.
            SeedOrResetSelfTestProfile();

            _services = new GcsAppServices();
            ApplyTheme(_services.Settings.Theme);

            var dialogs = new WpfAppDialogs();
            var viewModel = new MainViewModel(_services, dialogs);
            _viewModel = viewModel;
            var window = new MainWindow(AppliedTheme == "dark") { DataContext = viewModel };

            // TEMP DIAGNOSTIC: render the shell at a chosen viewport instead of the
            // maximized desktop size (OMEGA_SELFTEST_WIDTH / OMEGA_SELFTEST_HEIGHT),
            // so the responsive breakpoints can be screenshotted.
            if (Environment.GetEnvironmentVariable("OMEGA_SELFTEST") == "1"
                && int.TryParse(Environment.GetEnvironmentVariable("OMEGA_SELFTEST_WIDTH"), out var selftestWidth))
            {
                window.WindowState = WindowState.Normal;
                window.Width = Math.Max(window.MinWidth, selftestWidth);
                window.Height = int.TryParse(Environment.GetEnvironmentVariable("OMEGA_SELFTEST_HEIGHT"), out var selftestHeight)
                    ? Math.Max(window.MinHeight, selftestHeight)
                    : 900;
            }

            MainWindow = window;
            window.Show();
            Trace("2 shown");

            // TEMP DIAGNOSTIC: OMEGA_SELFTEST=1 replays generated frames through the real
            // pipeline and renders a workspace to a PNG (OMEGA_SELFTEST_TAB: 0/6/7 Operate
            // map / trajectory / globe, 1-4 Analyze sub-tabs, 5 Config) so the UI can be
            // verified without screen capture. OMEGA_SELFTEST_CMD additionally brings a
            // loopback link up and
            // submits the given line through the real console path, so the command
            // transcript (palette draft, [tx] echo) can be screenshotted too,
            // OMEGA_SELFTEST_REPLAY="<csv>" swaps the demo frames for a real flight-log
            // import + replay, and OMEGA_SELFTEST_CAM="1" serves a local MJPEG stream and
            // connects the camera panel to it. All removed once the visual regression
            // pass is done.
            if (Environment.GetEnvironmentVariable("OMEGA_SELFTEST") == "1")
            {
                // TEMP DIAGNOSTIC: capture any crash outside the selftest try/catch
                // (timer ticks, dispatcher callbacks) so a dead run leaves a reason.
                void Record(object? _, UnhandledExceptionEventArgs crash)
                {
                    try
                    {
                        File.WriteAllText(
                            Path.Combine(Path.GetTempPath(), "omega-selftest-error.txt"),
                            crash.ExceptionObject?.ToString() ?? "unknown crash");
                    }
                    catch
                    {
                        // Diagnostics only.
                    }
                }

                AppDomain.CurrentDomain.UnhandledException += Record;
                DispatcherUnhandledException += (_, e) =>
                {
                    Record(null, new UnhandledExceptionEventArgs(e.Exception, false));
                };

                Trace("3 selftest-if");
                _ = RunSelfTestAsync(window, _services);
            }
        }
        catch (Exception ex)
        {
            Trace("X startup-catch " + ex.Message);
            MessageBox.Show(
                $"The station could not start:{Environment.NewLine}{ex.Message}",
                "Omega GCS",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(-1);
        }
    }

    /// <summary>The palette merged at start ("light" or "dark"); the globe page boots into it.</summary>
    public string AppliedTheme { get; private set; } = "light";

    /// <summary>
    /// Merges the selected palette (settings &gt; Appearance, applies on start) followed by
    /// the icon set, which must come after the theme because Icon.Base defaults its
    /// Foreground to a theme brush. Swapping whole dictionaries at start keeps every
    /// StaticResource resolved exactly once, so no control has to re-resolve on a change.
    /// </summary>
    private void ApplyTheme(string theme)
    {
        // TEMP DIAGNOSTIC: OMEGA_SELFTEST_THEME="dark" screenshots the dark palette
        // without touching the persisted settings file (removed with the selftest).
        var dark = Environment.GetEnvironmentVariable("OMEGA_SELFTEST") == "1"
            ? Environment.GetEnvironmentVariable("OMEGA_SELFTEST_THEME") == "dark"
            : string.Equals(theme, "dark", StringComparison.OrdinalIgnoreCase);

        AppliedTheme = dark ? "dark" : "light";

        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri(
                dark ? "Themes/OmegaTheme.Dark.xaml" : "Themes/OmegaTheme.Light.xaml",
                UriKind.Relative),
        });
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("Themes/OmegaIcons.xaml", UriKind.Relative),
        });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // TEMP DIAGNOSTIC: stop the self-test MJPEG server with the rest of the self test.
        _selfTestCamera?.Dispose();
        _selfTestCamera = null;

        // View models first (unhook service events), then the services themselves.
        _viewModel?.Dispose();
        _viewModel = null;
        _services?.Dispose();
        _services = null;
        base.OnExit(e);
    }

    // ----- self test -------------------------------------------------------

    /// <summary>TEMP DIAGNOSTIC: append-only one-line log of the selftest flow.</summary>
    private static void Trace(string message)
    {
        try
        {
            File.AppendAllText(
                Path.Combine(Path.GetTempPath(), "omega-selftest-trace.txt"),
                $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch
        {
            // Diagnostics only.
        }
    }

    private static async Task RunSelfTestAsync(Window window, GcsAppServices services)
    {
        Trace("4 selftest-entry");
        try
        {
            var csv = Path.Combine(Path.GetTempPath(), "omega-gcs-selftest-frames.csv");
            Trace("5 before-csv");
            File.WriteAllLines(
                csv,
                new[]
                {
                    // Row 0 is the header, like the legacy LogDataFile flight logs.
                    "Team ID, Mission Time, Packet Count, Packet Type, Mode, SP1 Released, " +
                    "SP2 Released, Altitude, Temperature, Voltage, GPS Time, GPS Latitude, " +
                    "GPS Longitude, GPS Altitude, GPS Satellites, Software State, " +
                    "SP1 Packet Count, SP2 Packet Count, CMD Echo",
                }
                .Concat(BuildSelfTestFrames(Environment.GetEnvironmentVariable("OMEGA_SELFTEST_PROFILE3") == "1")));

            services.ImportSimulationCsv(csv);
            services.Replay.Interval = 35;

            services.CsvLogger.StartAll();

            services.StartSimulation();

            // TEMP DIAGNOSTIC: OMEGA_SELFTEST_REPLAY="<csv>" swaps the generated demo
            // frames for a real flight-log import + replay, so the log → field-definition
            // pipeline (rebuilt frames, SIMP ticks, replayed values) can be screenshotted.
            var replayCsv = Environment.GetEnvironmentVariable("OMEGA_SELFTEST_REPLAY");
            if (!string.IsNullOrEmpty(replayCsv) && services.ImportSimulationCsv(replayCsv))
                services.StartSimulation();

            // TEMP DIAGNOSTIC: OMEGA_SELFTEST_CAM="1" serves a local MJPEG stream (raw
            // TcpListener, no URL ACL / admin) with generated JPEG test cards and
            // connects the camera panel to it, so the floating video card can be
            // screenshotted live. UI thread on purpose: the test cards are WPF visuals.
            if (Environment.GetEnvironmentVariable("OMEGA_SELFTEST_CAM") == "1")
            {
                _selfTestCamera = new SelfTestCameraServer(BuildSelfTestCameraJpegs());
                services.Camera.Connect($"http://127.0.0.1:{_selfTestCamera.Port}/stream");
            }

            await Task.Delay(2200);

            var tab = int.TryParse(Environment.GetEnvironmentVariable("OMEGA_SELFTEST_TAB"), out var t)
                ? t
                : 0;

            var header = "unknown";
            await window.Dispatcher.InvokeAsync(() =>
            {
                if (window.DataContext is not MainViewModel main)
                    return;

                // A tighter zoom (default is 10) so the trail loop is legible in the PNG.
                main.Map.Zoom = 14;

                // Tab id -> workspace + inner tab: 0/6/7 Operate (map / trajectory scene
                // / globe), 1-4 Analyze (Graph, CSV Container, CSV Payload, CSV Data),
                // 5 Config. The workspace swap only updates the logical tree, so layout
                // must run before FindTabControl walks the visual one.
                var (workspace, inner) = tab switch
                {
                    1 => (GcsWorkspace.Analyze, 0),
                    2 => (GcsWorkspace.Analyze, 1),
                    3 => (GcsWorkspace.Analyze, 2),
                    4 => (GcsWorkspace.Analyze, 3),
                    5 => (GcsWorkspace.Config, -1),
                    _ => (GcsWorkspace.Operate, -1),
                };

                main.Workspace = workspace;
                header = workspace.ToString();

                if (tab == 6)
                {
                    main.Map.Stage = MapStage.Trajectory;
                    header = "Operate-3D";
                }

                if (tab == 7)
                {
                    // TEMP DIAGNOSTIC: OMEGA_GLOBE_OFFLINE=1 forces the page onto its
                    // vendored offline world imagery (NaturalEarthII) for the proof;
                    // set it before the stage switch so the ready snapshot carries it.
                    if (Environment.GetEnvironmentVariable("OMEGA_GLOBE_OFFLINE") == "1")
                        main.Map.GlobeOfflineImagery = true;

                    // The globe boots lazily on the stage switch; MapView may not have
                    // loaded yet, in which case GlobeHost starts from its constructor.
                    main.Map.Stage = MapStage.Globe;
                    header = "Operate-Globe";
                }

                // TEMP DIAGNOSTIC: submit a command through the real console path. The
                // link must be up for the legacy port-open gate, so swap to a loopback
                // UDP link for this run only (OS-picked listen port, uplink to the
                // proof listener the shell runs on this port — a dead port would ICMP-
                // fault the receive loop before the submit).
                var typedCommand = Environment.GetEnvironmentVariable("OMEGA_SELFTEST_CMD");
                if (!string.IsNullOrEmpty(typedCommand))
                {
                    services.Save(services.Settings with
                    {
                        Link = new Gcs.Transport.Links.LinkOptions
                        {
                            Kind = Gcs.Transport.Links.LinkOptions.UdpKind,
                            UdpListenPort = 0,
                            UdpRemoteHost = "127.0.0.1",
                            UdpRemotePort = 47999,
                        },
                    });
                    // Go through the view model so its status text and connected flag
                    // follow the link, exactly like the operator's Connect button.
                    main.Serial.ConnectCommand.Execute(null);
                    main.Cmd.CommandInput = typedCommand;
                    main.Cmd.SubmitCommand.Execute(null);
                }

                // TEMP DIAGNOSTIC: OMEGA_SELFTEST_DIRTY=1 makes one editor change so
                // the unsaved-changes badge and the Save enablement can be screenshotted.
                if (tab == 5 && Environment.GetEnvironmentVariable("OMEGA_SELFTEST_DIRTY") == "1")
                    main.ProfileManager.ProfileName += " (draft)";

                // TEMP DIAGNOSTIC: put a throwaway value in the masked password field so
                // the proof PNG shows that the saved secret is never displayed in clear.
                if (tab == 5 && Environment.GetEnvironmentVariable("OMEGA_SELFTEST_SECRET") == "1")
                    main.Settings.Password = "proof-only-secret";

                // TEMP DIAGNOSTIC: OMEGA_SELFTEST_PROFILE3=1 picks the seeded demo
                // profile in the picker and applies it live - the in-place swap
                // (parser, logger, payload cards, twin pods, chips, charts, grids) is
                // what the tab0 / tab5 captures then verify.
                if (Environment.GetEnvironmentVariable("OMEGA_SELFTEST_PROFILE3") == "1")
                {
                    var demo = main.ProfileManager.Entries.FirstOrDefault(e =>
                        e.FilePath?.EndsWith("demo-3payloads.json", StringComparison.OrdinalIgnoreCase) == true);

                    if (demo is not null)
                    {
                        main.ProfileManager.SelectedEntry = demo;
                        main.ProfileManager.ApplyDraftCommand.Execute(null);
                        Trace("P applied: " + main.ProfileManager.Status);
                    }
                    else
                    {
                        Trace("P demo entry not found in catalog");
                    }
                }

                window.UpdateLayout();

                if (inner >= 0 && FindTabControl(window) is { } tabs && inner < tabs.Items.Count)
                {
                    tabs.SelectedIndex = inner;
                    var sub = (tabs.SelectedItem as System.Windows.Controls.TabItem)
                                  ?.Header
                                  ?.ToString();
                    if (!string.IsNullOrEmpty(sub))
                        header = $"{header}-{sub}";
                }
            });

            // Longer than a frame interval: let the replay finish and the map tiles land
            // before the screenshot is taken. The globe additionally boots WebView2,
            // CesiumJS and its first tiles plus a camera fly-to - give it the time.
            await Task.Delay(tab == 7 ? 9500 : 1600);

            // TEMP DIAGNOSTIC: age the last frame before the capture so the stale banner
            // and the dimmed readouts can be screenshotted without touching the replay.
            if (int.TryParse(Environment.GetEnvironmentVariable("OMEGA_SELFTEST_DELAY_MS"), out var extraDelay)
                && extraDelay > 0)
            {
                await Task.Delay(extraDelay);
            }

            // Double await on purpose: awaiting the DispatcherOperation only waits for
            // the dispatch, not for the async delegate - the second await is what keeps
            // the globe capture from being cut off by the shutdown below.
            Task render = await window.Dispatcher.InvokeAsync(async () =>
            {
                Trace("7 render");
                var width = Math.Max(1, (int)window.ActualWidth);
                var height = Math.Max(1, (int)window.ActualHeight);

                // TEMP DIAGNOSTIC: the payload twin sits near the scroll fold of the
                // right column - pull it fully into view so the proof capture shows it.
                if (tab == 0 && FindElement<Views.PayloadTwinView>(window) is { } scrollTarget)
                {
                    DependencyObject? scroller = scrollTarget;
                    System.Windows.Controls.ScrollViewer? hostScroller = null;
                    while (scroller is not null)
                    {
                        if (scroller is System.Windows.Controls.ScrollViewer found)
                        {
                            hostScroller = found;
                            break;
                        }

                        scroller = System.Windows.Media.VisualTreeHelper.GetParent(scroller);
                    }

                    if (hostScroller is not null)
                    {
                        // TEMP DIAGNOSTIC: the limits proof needs the payload cards that
                        // live at the very end of the rail, past the twin.
                        if (Environment.GetEnvironmentVariable("OMEGA_SELFTEST_LIMITS") == "1")
                        {
                            hostScroller.ScrollToEnd();
                        }
                        else
                        {
                            Point top = scrollTarget.TranslatePoint(new Point(0, 0), hostScroller);
                            double needed = top.Y + scrollTarget.ActualHeight - hostScroller.ViewportHeight + 16;
                            if (needed > 0)
                                hostScroller.ScrollToVerticalOffset(hostScroller.VerticalOffset + needed);
                        }

                        hostScroller.UpdateLayout();
                    }
                }

                // TEMP DIAGNOSTIC: the limits editor lives at the end of the profile
                // card's scroll region - pull it into view so the proof capture shows it.
                if (tab == 5 && Environment.GetEnvironmentVariable("OMEGA_SELFTEST_LIMITS") == "1"
                    && FindElement<Views.ProfileManagerView>(window) is { } editorTarget)
                {
                    ScrollHostToEnd(editorTarget);
                }

                // TEMP DIAGNOSTIC: move keyboard focus to a named control before the
                // capture so the proof PNG shows the focus ring.
                var focusName = Environment.GetEnvironmentVariable("OMEGA_SELFTEST_FOCUS");
                if (!string.IsNullOrWhiteSpace(focusName)
                    && FindNamedElement(window, focusName) is { } focusTarget)
                {
                    focusTarget.Focus();
                    System.Windows.Input.Keyboard.Focus(focusTarget);
                    window.UpdateLayout();
                    Trace($"7 focus {focusName} on={focusTarget.IsKeyboardFocused}");
                }

                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
                    width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(window);

                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));

                var slug = string.Concat(header.Select(c => char.IsLetterOrDigit(c) ? c : '-'));
                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Temp", "opencode");
                Directory.CreateDirectory(dir);

                var pngPath = Path.Combine(dir, $"omega-gcs-selftest-tab{tab}-{slug}.png");
                using (var stream = File.Create(pngPath))
                {
                    encoder.Save(stream);
                }

                // Text twin of the screenshot: every visible string on that tab, so the
                // regression pass can be read as text even when the PNG cannot be viewed.
                var textPath = Path.Combine(dir, $"omega-gcs-selftest-tab{tab}-{slug}.txt");
                var text = CollectText(window);
                text.InsertRange(0, FontDiagnostics());

                // TEMP DIAGNOSTIC: payload twin card presence, so a missing card in the
                // dump says why (found / visible / module count).
                var twinEl = FindElement<Views.PayloadTwinView>(window);
                text.Add($"[twin] found={twinEl is not null} visible={twinEl?.IsVisible} " +
                         $"h={twinEl?.ActualHeight} w={twinEl?.ActualWidth} " +
                         $"modules={(window.DataContext as MainViewModel)?.PayloadTwin.Modules.Count}");

                // TEMP DIAGNOSTIC: profile picker state (catalog size, live profile,
                // persisted selection, startup error) for the text twin of the capture.
                var mainVm = window.DataContext as MainViewModel;
                text.Add($"[profile] entries={mainVm?.ProfileManager.Entries.Count} " +
                         $"active='{services.Profile.Name}' payloads={services.Profile.Payloads.Count} " +
                         $"path='{services.Settings.ProfilePath ?? "default"}' " +
                         $"error={services.ProfileError ?? "-"}");

                // TEMP DIAGNOSTIC: editor limit rows in view plus the profile's declared
                // total, so the text twin proves the per-section split without a click.
                if (mainVm is { } limitsVm)
                {
                    text.Add($"[limits] view={limitsVm.ProfileManager.Limits.Count} " +
                             $"profile={services.Profile.Limits.Count} " +
                             $"rows='{string.Join("; ", limitsVm.ProfileManager.Limits.Select(r => $"{r.Field} {r.Min}..{r.Max} {r.Severity}"))}'");
                }

                // TEMP DIAGNOSTIC: the header width policy as numbers - every grid
                // column's rendered width against its header's measured need, so a
                // font, palette or layout change that ever narrows a header flags
                // CLIP in the text twin before a screenshot has to catch it.
                var grids = new List<System.Windows.Controls.DataGrid>();
                Collect(window, grids);
                foreach (System.Windows.Controls.DataGrid probeGrid in grids)
                {
                    foreach (System.Windows.Controls.DataGridColumn column in probeGrid.Columns)
                    {
                        if (column.Header is not string header || header.Length == 0
                            || column.ActualWidth <= 0)
                        {
                            continue;
                        }

                        double need = HeaderNeed(header);
                        text.Add($"[col] '{header}' w={(int)column.ActualWidth} need={(int)need}" +
                                 (column.ActualWidth + 0.5 < need ? " CLIP" : ""));
                    }
                }

                File.WriteAllLines(textPath, text);

                // TEMP DIAGNOSTIC: the payload twin card gets its own close-up - a crop
                // of the window capture (rendering the subtree alone comes out blank
                // around the Viewport3D), so pod colours and legend stay legible.
                if (tab == 0 && FindElement<Views.PayloadTwinView>(window) is { } twin
                    && twin.ActualHeight > 10)
                {
                    Point origin = twin.TranslatePoint(new Point(0, 0), window);
                    int cropX = Math.Max(0, (int)origin.X);
                    int cropY = Math.Max(0, (int)origin.Y);
                    var crop = new System.Windows.Int32Rect(
                        cropX,
                        cropY,
                        Math.Min((int)twin.ActualWidth, width - cropX),
                        Math.Min((int)twin.ActualHeight, height - cropY));

                    if (crop.Width > 0 && crop.Height > 0)
                    {
                        var cropped = new System.Windows.Media.Imaging.CroppedBitmap(bitmap, crop);

                        var twinEncoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        twinEncoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(cropped));

                        var twinPath = Path.Combine(dir, $"omega-gcs-selftest-tab{tab}-{slug}-twin.png");
                        using (var twinStream = File.Create(twinPath))
                        {
                            twinEncoder.Save(twinStream);
                        }
                    }
                }

                // TEMP DIAGNOSTIC: RenderTargetBitmap only sees the WPF tree - the
                // globe lives in its own HWND, so the page gets its own capture from
                // WebView2 itself (this file is the globe proof).
                if (tab == 7)
                {
                    var globePath = Path.Combine(dir, $"omega-gcs-selftest-tab{tab}-{slug}-globe.png");
                    var meta = new System.Text.StringBuilder();
                    if (FindElement<Views.MapView>(window) is { } mapView)
                    {
                        meta.AppendLine($"mapView found; Globe.IsLoaded={mapView.Globe.IsLoaded}; " +
                                       $"Panel.Visibility={mapView.GlobePanel.Visibility}; " +
                                       $"core={mapView.Globe.CoreWebView2 is not null}");
                        if (mapView.Globe.CoreWebView2 is { } web)
                        {
                            for (var attempt = 1; attempt <= 4; attempt++)
                            {
                                await Task.Delay(500);
                                try
                                {
                                    using var memory = new MemoryStream();
                                    await web.CapturePreviewAsync(
                                        Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png,
                                        memory);
                                    meta.AppendLine($"attempt {attempt}: {memory.Length} bytes");
                                    if (memory.Length > 0)
                                    {
                                        memory.Position = 0;
                                        await using var stream = File.Create(globePath);
                                        await memory.CopyToAsync(stream);
                                        break;
                                    }
                                }
                                catch (Exception capture)
                                {
                                    meta.AppendLine($"attempt {attempt}: {capture.Message}");
                                }
                            }

                            try
                            {
                                var probe = await web.ExecuteScriptAsync(
                                    "JSON.stringify({ pending: window.__omega.pending," +
                                    " errors: window.__omega.errors," +
                                    " layers: window.__omega.viewer.imageryLayers.length," +
                                    " url: (window.__omega.viewer.imageryLayers.get(0).imageryProvider||{}).url || null," +
                                    " req: performance.getEntriesByType('resource')" +
                                    "   .filter(function(r){return r.name.indexOf('openstreetmap')>=0}).length," +
                                    " camH: Math.round((window.__omega.viewer.camera.positionCartographic||{}).height)," +
                                    " camLL: (function(){var c=window.__omega.viewer.camera.positionCartographic;" +
                                    "  return c?[Math.round(c.longitude*180/Math.PI*100)/100, Math.round(c.latitude*180/Math.PI*100)/100]:null})()," +
                                    " first: window.__omega.first," +
                                    " imagery: window.__omega.imagery," +
                                    " order: window.__omega.order," +
                                    " last: (performance.getEntriesByType('resource')" +
                                    "   .filter(function(r){return r.name.indexOf('openstreetmap')>=0}).slice(-1)[0]||{}).name || null," +
                                    " sphere: window.__omega.sphere || null," +
                                    " loaded: window.__omega.viewer.scene.globe.tilesLoaded })");
                                meta.AppendLine($"page: {probe}");
                            }
                            catch (Exception script)
                            {
                                meta.AppendLine($"probe: {script.Message}");
                            }
                        }
                    }
                    else
                    {
                        meta.AppendLine("MapView NOT found in the visual tree");
                    }

                    File.WriteAllText(globePath + ".meta.txt", meta.ToString());
                }
            });

            await render;

            services.StopSimulation();
            await window.Dispatcher.InvokeAsync(() => Application.Current?.Shutdown(0));
        }
        catch (Exception ex)
        {
            Trace("X selftest-catch " + ex.Message);
            try
            {
                File.WriteAllText(
                    Path.Combine(Path.GetTempPath(), "omega-selftest-error.txt"),
                    ex.ToString());
            }
            catch
            {
                // Diagnostics only.
            }

            await window.Dispatcher.InvokeAsync(() => Application.Current?.Shutdown(-2));
        }
    }

    /// <summary>Visual-tree lookup: the shell keeps its TabControl anonymous in XAML.</summary>
    private static System.Windows.Controls.TabControl? FindTabControl(DependencyObject root)
        => FindElement<System.Windows.Controls.TabControl>(root);

    /// <summary>Depth-first visual-tree lookup of the first element of a type.</summary>
    private static T? FindElement<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match)
            return match;

        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            if (FindElement<T>(System.Windows.Media.VisualTreeHelper.GetChild(root, i)) is { } found)
                return found;
        }

        return null;
    }

    /// <summary>Depth-first visual-tree lookup of the first element with this x:Name.</summary>
    private static FrameworkElement? FindNamedElement(DependencyObject root, string name)
    {
        if (root is FrameworkElement element && element.Name == name)
            return element;

        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            if (FindNamedElement(System.Windows.Media.VisualTreeHelper.GetChild(root, i), name) is { } found)
                return found;
        }

        return null;
    }

    /// <summary>Scrolls the nearest ScrollViewer hosting <paramref name="target"/> to its end.</summary>
    private static void ScrollHostToEnd(DependencyObject target)
    {
        DependencyObject? node = target;
        while (node is not null)
        {
            if (node is System.Windows.Controls.ScrollViewer scroller)
            {
                scroller.ScrollToEnd();
                scroller.UpdateLayout();
                return;
            }

            node = System.Windows.Media.VisualTreeHelper.GetParent(node);
        }
    }

    /// <summary>Depth-first visual-tree collection of every element of a type.</summary>
    private static void Collect<T>(DependencyObject root, List<T> hits) where T : DependencyObject
    {
        if (root is T match)
            hits.Add(match);

        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
            Collect<T>(System.Windows.Media.VisualTreeHelper.GetChild(root, i), hits);
    }

    /// <summary>
    /// Rendered need of one grid header: its text at the header style's exact metrics
    /// (Plus Jakarta Sans SemiBold at Size.Xs, DataGrid.Header padding 10,8) - the same
    /// measure the column floors in the CSV views were sized against.
    /// </summary>
    private static double HeaderNeed(string text)
    {
        var formatted = new System.Windows.Media.FormattedText(
            text,
            System.Globalization.CultureInfo.CurrentCulture,
            System.Windows.FlowDirection.LeftToRight,
            new System.Windows.Media.Typeface(
                OmegaFonts.Ui,
                System.Windows.FontStyles.Normal,
                System.Windows.FontWeights.SemiBold,
                System.Windows.FontStretches.Normal),
            12.0,
            System.Windows.Media.Brushes.Black,
            1.0);

        return Math.Ceiling(formatted.Width) + 20;
    }

    /// <summary>
    /// Every string actually painted on screen, in tree order (TextBlocks, text boxes,
    /// button/checkbox/tab captions) - the readable twin of the screenshot.
    /// </summary>
    private static List<string> CollectText(DependencyObject root)
    {
        var lines = new List<string>();
        CollectText(root, lines);
        return lines;
    }

    private static void CollectText(DependencyObject node, List<string> lines)
    {
        if (lines.Count >= 800)
            return;

        if (node is System.Windows.UIElement { IsVisible: false })
            return;

        switch (node)
        {
            case System.Windows.Controls.TextBlock text:
                Add(text.Text);
                break;

            case System.Windows.Controls.TextBox box:
                Add(box.Text);
                break;

            case System.Windows.Controls.ContentControl control when control.Content is string content:
                Add(content);
                break;

            case System.Windows.Controls.HeaderedContentControl headed when headed.Header is string header:
                Add(header);
                break;
        }

        void Add(string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                lines.Add(value.Trim());
        }

        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            CollectText(System.Windows.Media.VisualTreeHelper.GetChild(node, i), lines);
        }
    }

    /// <summary>
    /// Proves the two custom families really load from the output folder (a missing
    /// Plus Jakarta Sans / JetBrains Mono would silently fall back to Segoe UI).
    /// </summary>
    private static List<string> FontDiagnostics()
    {
        var lines = new List<string>();

        try
        {
            foreach (var key in new[] { "Font.Ui", "Font.Mono" })
            {
                if (Application.Current.TryFindResource(key) is System.Windows.Media.FontFamily family)
                    lines.Add($"[{key}] source={family.Source} names={string.Join("|", family.FamilyNames.Values)}");
            }

            var folder = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts");
            lines.Add($"[Assets/Fonts] {string.Join(", ", Directory.Exists(folder) ? Directory.GetFiles(folder, "*.ttf").Select(Path.GetFileName) : Array.Empty<string>())}");
        }
        catch (Exception ex)
        {
            lines.Add($"[fonts] {ex.Message}");
        }

        lines.Add("---");
        return lines;
    }

    /// <summary>
    /// TEMP DIAGNOSTIC: OMEGA_SELFTEST_PROFILE3=1 seeds a 3-payload demo profile file
    /// into the Profiles folder; OMEGA_SELFTEST_LIMITS=1 seeds and selects a limits
    /// profile the demo frames breach; OMEGA_SELFTEST_PROFILE_RESET=1 deletes those
    /// files and restores the default profile selection. Runs before the services are
    /// built, so the picker catalog and the startup resolution both see the intended
    /// state.
    /// </summary>
    private static void SeedOrResetSelfTestProfile()
    {
        try
        {
            string folder = ProfileCatalog.DefaultFolder;
            string demoPath = Path.Combine(folder, "demo-3payloads.json");

            if (Environment.GetEnvironmentVariable("OMEGA_SELFTEST_PROFILE_RESET") == "1")
            {
                if (File.Exists(demoPath))
                    File.Delete(demoPath);

                string limitsPath = Path.Combine(folder, "demo-limits.json");
                if (File.Exists(limitsPath))
                    File.Delete(limitsPath);

                string fixtureFolder = Path.Combine(folder, "models");
                if (Directory.Exists(fixtureFolder))
                    Directory.Delete(fixtureFolder, recursive: true);

                var store = new Gcs.Transport.Settings.AppSettingsStore(new DpapiSecretProtector());
                var settings = store.Load();
                if (settings.ProfilePath is not null)
                    store.Save(settings with { ProfilePath = null });

                Trace("P reset: demo profile removed, default selection restored");
                return;
            }

            // TEMP DIAGNOSTIC: OMEGA_SELFTEST_LIMITS=1 selects a standard-wire profile
            // whose dashboard limits the demo frames deliberately breach (voltage warn,
            // temperature danger, both payload rotations, plus an in-range satellite
            // floor), so the Operate screenshot proves the alarm colouring end to end.
            if (Environment.GetEnvironmentVariable("OMEGA_SELFTEST_LIMITS") == "1")
            {
                var limited = LegacyMissionProfile.Create() with
                {
                    Name = "Demo limits",
                    Limits =
                    [
                        new FieldLimit { Scope = "container", Field = "voltage", Min = 30, Severity = "warn" },
                        new FieldLimit { Scope = "container", Field = "temperature", Max = 29, Severity = "danger" },
                        new FieldLimit { Scope = "container", Field = "gpsSatellites", Min = 4, Severity = "danger" },
                        new FieldLimit { Scope = "sp1", Field = "rotationRate", Max = 36, Severity = "danger" },
                        new FieldLimit { Scope = "sp2", Field = "rotationRate", Max = 33, Severity = "warn" },
                    ],
                };

                var limitsSaved = new ProfileCatalog(folder).Save(limited, "demo-limits");
                if (limitsSaved.Error is null)
                {
                    var limitsStore = new Gcs.Transport.Settings.AppSettingsStore(new DpapiSecretProtector());
                    limitsStore.Save(limitsStore.Load() with { ProfilePath = limitsSaved.FilePath });
                }

                Trace($"L seeded: {limitsSaved.FilePath} error={limitsSaved.Error ?? "-"}");
            }

            if (Environment.GetEnvironmentVariable("OMEGA_SELFTEST_PROFILE3") != "1")
                return;

            MissionProfile legacy = LegacyMissionProfile.Create();

            // sp3 clones the sp1 block's field layout, rebased past every index in use
            // (19..25 + 14 = 33..39), so the demo profile is schema-valid and the
            // 52-field replay frames decode into three payloads.
            PayloadBinding sp3 = new()
            {
                Name = "sp3",
                Fields = legacy.Payloads[0].Fields
                    .Select(f => f with { Index = f.Index + 14 })
                    .ToArray(),
            };

            // TEMP DIAGNOSTIC: fixture OBJ shapes next to the profile file (the twin
            // resolves relative model paths against the profile folder first), so the
            // screenshot proves shell + pod models render instead of the built-ins.
            string models = Path.Combine(folder, "models");
            Directory.CreateDirectory(models);
            File.WriteAllText(Path.Combine(models, "demo-shell.obj"), DemoShellObj);
            File.WriteAllText(Path.Combine(models, "demo-pod1.obj"), DemoPyramidObj);
            File.WriteAllText(Path.Combine(models, "demo-pod2.obj"), DemoTetraObj);
            File.WriteAllText(Path.Combine(models, "demo-pod3.obj"), DemoOctaObj);

            // Per-payload attitude: Yaw / Pitch / Roll custom fields past the frame's
            // canonical positions (sp1 40..42, sp2 43..45, sp3 46..48); each pod then
            // orients from its own wire in the twin. The container gets the same at
            // 49..51 - a fixed east-facing pose, so the shell axis is stable and the
            // orbit-proof camera can look straight down it at the whole pod ring.
            // Type must be declared: an undeclared custom field resolves as text, and
            // a text-typed field never becomes an angle (AttitudeSample rejects it).
            PayloadBinding WithAttitude(PayloadBinding payload, int baseIndex) => payload with
            {
                Fields = payload.Fields
                    .Append(new FieldBinding { Field = "Yaw", Index = baseIndex, Scale = 1.0, Type = "double" })
                    .Append(new FieldBinding { Field = "Pitch", Index = baseIndex + 1, Scale = 1.0, Type = "double" })
                    .Append(new FieldBinding { Field = "Roll", Index = baseIndex + 2, Scale = 1.0, Type = "double" })
                    .ToArray(),
            };

            var demo = legacy with
            {
                Name = "Demo 3 payloads",
                Wire = legacy.Wire with { RequireFieldCount = 52 },
                ContainerModel = "models/demo-shell.obj",
                Container = legacy.Container
                    .Append(new FieldBinding { Field = "Yaw", Index = 49, Scale = 1.0, Type = "double" })
                    .Append(new FieldBinding { Field = "Pitch", Index = 50, Scale = 1.0, Type = "double" })
                    .Append(new FieldBinding { Field = "Roll", Index = 51, Scale = 1.0, Type = "double" })
                    .ToArray(),
                Payloads = new[]
                {
                    WithAttitude(legacy.Payloads[0], 40) with { Model = "models/demo-pod1.obj" },
                    WithAttitude(legacy.Payloads[1], 43) with { Model = "models/demo-pod2.obj" },
                    WithAttitude(sp3, 46) with { Model = "models/demo-pod3.obj" },
                },
            };

            var saved = new ProfileCatalog(folder).Save(demo, "demo-3payloads");
            Trace($"P seeded: {saved.FilePath} error={saved.Error ?? "-"}");
        }
        catch (Exception ex)
        {
            Trace("P seed-fail " + ex.Message);
        }
    }

    // TEMP DIAGNOSTIC: fixture OBJ shapes for the self-test 3D model proof - a
    // hexagonal prism shell and three distinct pod solids (pyramid, tetrahedron,
    // octahedron), obviously not the built-in tube-and-box. Hardening removes
    // these with the rest of the self-test block.
    private const string DemoShellObj = """
        # Omega self-test fixture: slim hexagonal prism (TEMP)
        v 0.35 0 0
        v 0.175 0 0.303
        v -0.175 0 0.303
        v -0.35 0 0
        v -0.175 0 -0.303
        v 0.175 0 -0.303
        v 0.35 3 0
        v 0.175 3 0.303
        v -0.175 3 0.303
        v -0.35 3 0
        v -0.175 3 -0.303
        v 0.175 3 -0.303
        v 0 0 0
        v 0 3 0
        f 1 2 8 7
        f 2 3 9 8
        f 3 4 10 9
        f 4 5 11 10
        f 5 6 12 11
        f 6 1 7 12
        f 13 2 1
        f 13 3 2
        f 13 4 3
        f 13 5 4
        f 13 6 5
        f 13 1 6
        f 14 7 8
        f 14 8 9
        f 14 9 10
        f 14 10 11
        f 14 11 12
        f 14 12 7
        """;

    private const string DemoPyramidObj = """
        # Omega self-test fixture: square pyramid (TEMP)
        v -0.5 -0.4 -0.5
        v 0.5 -0.4 -0.5
        v 0.5 -0.4 0.5
        v -0.5 -0.4 0.5
        v 0 0.6 0
        f 1 2 5
        f 2 3 5
        f 3 4 5
        f 4 1 5
        f 1 4 3 2
        """;

    private const string DemoTetraObj = """
        # Omega self-test fixture: tetrahedron (TEMP)
        v 0 0.6 0
        v 0.55 -0.4 0.32
        v -0.55 -0.4 0.32
        v 0 -0.4 -0.64
        f 1 2 3
        f 1 3 4
        f 1 4 2
        f 2 4 3
        """;

    private const string DemoOctaObj = """
        # Omega self-test fixture: octahedron (TEMP)
        v 0 0.7 0
        v 0.5 0 0
        v 0 0 0.5
        v -0.5 0 0
        v 0 0 -0.5
        v 0 -0.7 0
        f 1 2 3
        f 1 3 4
        f 1 4 5
        f 1 5 2
        f 6 3 2
        f 6 4 3
        f 6 5 4
        f 6 2 5
        """;

    /// <summary>
    /// 60 telemetry frames in the Data_Dummy_GUI_Bamantara.ino shape (33 fields) with
    /// drifting values, so altitude/voltage/temperature cards and the CSV grids show life.
    /// With <paramref name="threePayloads"/> each frame carries one more 7-field sp3
    /// block (40 fields total) for the profile-picker live-swap proof.
    /// </summary>
    private static string[] BuildSelfTestFrames(bool threePayloads)
    {
        const int count = 60;
        var lines = new string[count];

        for (var i = 0; i < count; i++)
        {
            var seconds = (10 + i) % 60;
            var minutes = (10 + i) / 60;
            var mission = $"15:{minutes:00}:{seconds:00}";
            var gpsTime = $"03:{minutes:00}:{seconds:00}";

            var altitude = 380 - (i * 4) + ((i % 5) * 3);
            var temperature = 29.5 + ((i % 7) * 0.4);
            var voltage = Math.Round(29.7 - (i * 0.02), 2);
            var sp1Altitude = 435 - (i * 3);
            var sp2Altitude = 400 - (i * 2);

            // A slow elliptical loop around the launch point (~60 m per frame), so the
            // map trail, the distance read-out and the 3D trajectory have a visible
            // shape in the self-test screenshot instead of a single dot. The base sits
            // near a typical GCS position so the loop is in frame when the map centres
            // on the location service (falling back to the loop itself when no fix is
            // available).
            var angle = i * (Math.PI / 15); // 60 frames = 2 laps
            var latitude = -6.2400 + (0.004 * Math.Sin(angle));
            var longitude = 106.6200 + (0.006 * Math.Cos(angle));

            var fields = new List<string>
            {
                "2722",
                mission,
                $"{100 + i:0000}",
                "C",
                "F",
                "N",
                "N",
                altitude.ToString("0"),
                temperature.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
                voltage.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                gpsTime,
                latitude.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
                longitude.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
                "62.8",
                "6",
                "SP2Release",
                $"{45 + i:0000}",
                $"{20 + i:0000}",
                "SP2XON",
                "2722",
                mission,
                $"{45 + i:0000}",
                "SP1",
                sp1Altitude.ToString(),
                "29.7",
                "37",
                "2722",
                mission,
                $"{20 + i:0000}",
                "SP2",
                sp2Altitude.ToString(),
                "30",
                "35",
            };

            // TEMP DIAGNOSTIC: sp3 block (fields 33..39) for the live-swap proof; the
            // 33-field parser rejects these frames until the demo profile is applied.
            // Fields 40..48 then carry per-payload Yaw / Pitch / Roll - each pod of the
            // twin orients from its own stream - and 49..51 lock the container to a
            // level east-facing pose for the orbit-proof screenshot camera.
            if (threePayloads)
            {
                fields.AddRange(new[]
                {
                    "2722",
                    mission,
                    $"{30 + i:0000}",
                    "SP3",
                    (420 - (i * 2)).ToString(),
                    "29.9",
                    "36",
                    $"{40 + i}", "20", "0",
                    "200", $"{35 + (i / 2)}", "15",
                    "300", "-10", $"{-25 + (i / 3)}",
                    "90", "0", "0",
                });
            }

            lines[i] = string.Join(",", fields);
        }

        return lines;
    }

    /// <summary>
    /// TEMP DIAGNOSTIC: eight 480x270 JPEG test cards (colour + frame number + progress
    /// bar) cycled by <see cref="SelfTestCameraServer"/>, so the camera panel shows
    /// visibly changing live frames in the screenshot.
    /// </summary>
    private static byte[][] BuildSelfTestCameraJpegs()
    {
        var palette = new[]
        {
            Color.FromRgb(24, 52, 104),   // navy
            Color.FromRgb(186, 84, 21),   // orange
            Color.FromRgb(150, 34, 44),   // red
            Color.FromRgb(26, 110, 70),   // green
            Color.FromRgb(22, 112, 122),  // teal
            Color.FromRgb(92, 44, 128),   // purple
            Color.FromRgb(150, 116, 20),  // gold
            Color.FromRgb(44, 58, 76),    // slate
        };

        const int width = 480;
        const int height = 270;
        var frames = new byte[palette.Length][];
        var typeface = new Typeface(
            new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

        for (var i = 0; i < palette.Length; i++)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(palette[i]), null, new Rect(0, 0, width, height));

                var number = new FormattedText(
                    $"{i:00}",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    typeface,
                    96,
                    Brushes.White,
                    1.0);
                dc.DrawText(number, new Point((width - number.Width) / 2, (height - number.Height) / 2 - 14));

                var label = new FormattedText(
                    "OMEGA CAM - MJPEG",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    typeface,
                    16,
                    Brushes.White,
                    1.0);
                dc.DrawText(label, new Point((width - label.Width) / 2, 22));

                // The bar grows with the frame index, so motion survives into the PNG.
                var barWidth = (width - 80) * (i + 1) / palette.Length;
                dc.DrawRectangle(Brushes.White, null, new Rect(40, height - 34, barWidth, 8));
            }

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);

            var encoder = new JpegBitmapEncoder { QualityLevel = 70 };
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            frames[i] = stream.ToArray();
        }

        return frames;
    }

    /// <summary>
    /// TEMP DIAGNOSTIC: minimal loopback MJPEG server for OMEGA_SELFTEST_CAM. A raw
    /// TcpListener (no HttpListener, so no URL ACL or admin rights) that answers one GET
    /// with multipart/x-mixed-replace parts and then pumps the given frames at ~12 fps
    /// until disposed. Removed with the rest of the self-test block.
    /// </summary>
    private sealed class SelfTestCameraServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly IReadOnlyList<byte[]> _frames;
        private int _next;

        public SelfTestCameraServer(IReadOnlyList<byte[]> frames)
        {
            _frames = frames;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoopAsync);
        }

        public int Port { get; }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            _cts.Dispose();
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token);
                }
                catch
                {
                    return; // Listener stopped (dispose).
                }

                _ = Task.Run(() => ServeAsync(client));
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();

                    // Swallow the request headers, then stream until shutdown.
                    var pending = new List<byte>(256);
                    var chunk = new byte[1024];
                    while (!HasHeaderEnd(pending))
                    {
                        var read = await stream.ReadAsync(chunk, _cts.Token);
                        if (read == 0)
                            return;
                        for (var i = 0; i < read; i++)
                            pending.Add(chunk[i]);
                    }

                    var head = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 200 OK\r\n" +
                        "Content-Type: multipart/x-mixed-replace; boundary=frame\r\n" +
                        "Cache-Control: no-cache\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(head, _cts.Token);

                    while (!_cts.IsCancellationRequested)
                    {
                        var jpeg = _frames[_next++ % _frames.Count];
                        var part = Encoding.ASCII.GetBytes(
                            "--frame\r\nContent-Type: image/jpeg\r\nContent-Length: " +
                            jpeg.Length +
                            "\r\n\r\n");
                        await stream.WriteAsync(part, _cts.Token);
                        await stream.WriteAsync(jpeg, _cts.Token);
                        await stream.WriteAsync(Encoding.ASCII.GetBytes("\r\n"), _cts.Token);
                        await Task.Delay(80, _cts.Token);
                    }
                }
                catch
                {
                    // Client gone or shutting down.
                }
            }
        }

        private static bool HasHeaderEnd(List<byte> pending)
        {
            if (pending.Count < 4)
                return false;

            var n = pending.Count;
            return pending[n - 4] == '\r' && pending[n - 3] == '\n'
                && pending[n - 2] == '\r' && pending[n - 1] == '\n';
        }
    }
}
