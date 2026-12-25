using System.IO;
using Gcs.Core.Parsing;
using Gcs.Core.Profile;
using Gcs.Core.Storage;
using System.Windows.Media;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Omega_Ground_Control_Station;
using Omega_Ground_Control_Station.Services;
using Omega_Ground_Control_Station.ViewModels;
using Omega_Ground_Control_Station.Views;

namespace Gcs.UiTests;

/// <summary>
/// Constructs every WPF view with the real theme dictionaries and a real view-model graph.
/// This catches missing StaticResource keys, bad bindings that throw during construction,
/// and view-model wiring mistakes without needing an interactive desktop.
/// </summary>
public sealed class UiSmokeTests
{
    [Fact]
    public void Every_Workspace_View_Constructs_With_Theme_Resources()
    {
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                Run();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(180)), "UI smoke test timed out.");
        Assert.Null(failure);
    }

    private static void Run()
    {
        var app = new Application
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown,
        };

        // A binding that silently resolves to nothing is how moved XAML breaks.
        var bindingErrors = new BindingErrorLog();
        System.Diagnostics.PresentationTraceSources.Refresh();
        System.Diagnostics.PresentationTraceSources.DataBindingSource.Switch.Level = System.Diagnostics.SourceLevels.Error;
        System.Diagnostics.PresentationTraceSources.DataBindingSource.Listeners.Add(bindingErrors);

        app.Resources["BoolToVisibility"] = new BooleanToVisibilityConverter();
        AddTheme(app, "Themes/OmegaTheme.Light.xaml");
        AddTheme(app, "Themes/OmegaIcons.xaml");

        using var services = new GcsAppServices();
        var viewModel = new MainViewModel(services, new NoDialogs());

        try
        {
            AssertView(new TopBarView { DataContext = viewModel });
            AssertView(new StatusRailView { DataContext = viewModel });
            AssertView(new OperateView { DataContext = viewModel });
            AssertView(new AnalyzeView { DataContext = viewModel });
            AssertView(new ConfigView { DataContext = viewModel });

            AssertView(new SessionsView { DataContext = viewModel.Sessions });
            AssertView(new EventsView { DataContext = viewModel.Events });
            AssertView(new StreamsView { DataContext = viewModel.Streams });
            AssertView(new GraphView { DataContext = viewModel.Graph });
            AssertView(new CsvContainerView { DataContext = viewModel.CsvContainer });
            AssertView(new CsvPayloadView { DataContext = viewModel.CsvPayload });
            AssertView(new CsvDataView { DataContext = viewModel.CsvData });
            AssertView(new MapView { DataContext = viewModel.Map });
            AssertView(new PayloadTwinView { DataContext = viewModel.PayloadTwin });
            AssertView(new CameraView { DataContext = viewModel.Camera });
            AssertView(new SettingsView { DataContext = viewModel.Settings });
            AssertView(new ProfileManagerView { DataContext = viewModel.ProfileManager });

            // The reference profile at laptop size, to compare the pack layouts with.
            Capture(new OperateView { DataContext = viewModel }, "operate-laptop-reference", 1366, 660);

            // The shipped CanSat pack, installed next to the app, drawn with a frame in it.
            var loader = new ProfileLoader();
            MissionProfile? pack = loader.FromJson(File.ReadAllText(
                Path.Combine(AppContext.BaseDirectory, ProfileCatalog.FolderName, "cansat-2027.json")));
            Assert.True(pack is not null, loader.LastError);
            Assert.True(services.ApplyProfile(pack!, null));

            // A short flight through the real pipeline, so every view model has data.
            for (int i = 0; i < 20; i++)
            {
                Assert.True(services.ApplyReplayLine(
                    $"1000C,{i}.0,{i + 1},2,F,{100 + i * 7}.5,{100100 - i * 80},25.1,7.4,120,0x0,ASCENT,CXON",
                    services.Settings.TeamId is null ? null : 1000));
                Assert.True(services.ApplyReplayLine(
                    $"1000P,F,{i}.0,{i + 1},2,{99 + i * 7}.5,-{i}.5,100120,3.9,80,10:11:12,120.0,37.2,-80.4,9," +
                    "0.1,0.2,0.3,0.001,0.002,9.810,10,20,30,4.10,4.05,0x3,CXON,0.5,42",
                    services.Settings.TeamId is null ? null : 1000));
                Pump(TimeSpan.FromMilliseconds(30));
            }

            StreamCard container = viewModel.Streams.Streams[0];
            Assert.Equal(100.5, container.Charts.Single(chart => chart.Title == "ALTITUDE (m)").Points[0].Y);

            // A container frame far above the PocketQube must not move the map's altitude.
            double pocketQubeAltitude = viewModel.Map.ContainerAltitude;
            Assert.True(services.ApplyReplayLine(
                "1000C,20.0,21,2,F,900.0,98000,25.1,7.4,120,0x0,ASCENT,CXON", 1000));
            Pump(TimeSpan.FromMilliseconds(200));
            Assert.Equal(pocketQubeAltitude, viewModel.Map.ContainerAltitude);
            Assert.Equal("37.2000", viewModel.FlightData.GpsLatitude); // from the second stream

            // The whole window, rails and top bar included, at laptop and minimum size.
            // Some history, so the command card is judged when in use.
            foreach (string line in new[] { "CMD,1000,CX,ON", "CMD,1000,SIM,ENABLE", "CMD,1000,SIM,ACTIVATE" })
            {
                viewModel.Cmd.CommandInput = line;
                viewModel.Cmd.SubmitCommand.Execute(null);
            }

            foreach (string line in new[] { "CMD,1000,CX,ON", "CMD,1000,SIM,ENABLE" })
            {
                services.Commands.RecordSent(line[9..], line, 1, 0, DateTimeOffset.UtcNow);
            }

            services.Alarms.Raise("shot", Gcs.Core.Health.AlarmSeverity.Danger,
                "LIMIT · pocketqube VOLTAGE", "Outside 3.5 to 4.3", reading: "3.2 V");
            Pump(TimeSpan.FromMilliseconds(200));

            Capture(new SessionsView { DataContext = viewModel.Sessions }, "sessions", 1366, 900);
            viewModel.Settings.LinkKind = Gcs.Transport.Links.LinkOptions.UdpKind;
            Capture(new SettingsView { DataContext = viewModel.Settings }, "settings", 900, 2600);
            Capture(new EventsView { DataContext = viewModel.Events }, "events", 1366, 700);
            Capture(new CsvContainerView { DataContext = viewModel.CsvContainer }, "csv", 1366, 700);

            var shell = new MainWindow();
            var content = (FrameworkElement)shell.Content;
            shell.Content = null;
            content.DataContext = viewModel;
            content.Resources.MergedDictionaries.Add(shell.Resources);
            foreach ((string name, int width, int height) in
                     new[] { ("window-full", 1920, 1032), ("window-laptop", 1366, 720), ("window-minimum", 1024, 720) })
            {
                viewModel.SetViewport(width, height);
                Capture(content, name, width, height);
            }

            var client = Omega_Ground_Control_Station.Services.MapTilerProvider.Client;
            Omega_Ground_Control_Station.Services.MapTilerProvider.Client =
                Omega_Ground_Control_Station.Services.MapTilerProvider.CreateClient(
                    new MapTilerProviderTests.FakeTiles(System.Net.HttpStatusCode.OK));
            viewModel.Map.MapTilerKey = "test-key";
            viewModel.SetViewport(1920, 1032);
            Capture(content, "window-maptiler", 1920, 1032);
            // Again, once earlier tile requests have finished.
            Capture(content, "window-maptiler-settled", 1920, 1032);
            viewModel.Map.Zoom = 18;
            Capture(content, "window-maptiler-zoom18", 1920, 1032);

            viewModel.Map.ReportMapTile("an-earlier-key", 403);
            Assert.Empty(viewModel.Map.MapProblem);
            viewModel.Map.ReportMapTile("test-key", 404);
            Assert.Contains("404", viewModel.Map.MapProblem);
            Capture(content, "window-maptiler-problem", 1920, 1032);
            viewModel.Map.ReportMapTile("test-key", 200);
            Assert.Empty(viewModel.Map.MapProblem);
            viewModel.Map.Zoom = 10;
            viewModel.Map.MapTilerKey = string.Empty;
            Omega_Ground_Control_Station.Services.MapTilerProvider.Client = client;

            viewModel.SetViewport(1366, 720);
            viewModel.ShowAnalyzeCommand.Execute(null);
            Capture(content, "analyze-first", 1366, 720);
            FindDescendant<TabControl>(content)!.SelectedIndex = 2;
            Capture(content, "window-streams-laptop", 1366, 720);
            viewModel.ShowOperateCommand.Execute(null);

            // A limit, so a real frame raises the alarm with its measured value.
            Assert.True(services.ApplyProfile(pack! with
            {
                Limits = new[] { new FieldLimit { Scope = "pocketqube", Field = "VOLTAGE", Min = 3.5, Max = 4.3 } },
            }, null));

            // Connected and in flight, over a real UDP link.
            int port;
            using (var probe = new System.Net.Sockets.UdpClient(0))
                port = ((System.Net.IPEndPoint)probe.Client.LocalEndPoint!).Port;
            services.Save(services.Settings with
            {
                Link = new Gcs.Transport.Links.LinkOptions { Kind = Gcs.Transport.Links.LinkOptions.UdpKind, UdpListenPort = port },
            });
            viewModel.Serial.ToggleConnectionCommand.Execute(null);
            Pump(TimeSpan.FromMilliseconds(500));
            using (var vehicle = new System.Net.Sockets.UdpClient())
            {
                for (int i = 0; i < 12; i++)
                {
                    byte[] frame = System.Text.Encoding.ASCII.GetBytes(
                        $"1000C,{30 + i}.0,{40 + i},3,F,{300 + i * 9}.0,{96000 - i * 90},24.0,7.3,130,0x0,ASCENT,CXON\r\n");
                    vehicle.Send(frame, frame.Length, "127.0.0.1", port);
                    // The PocketQube reports the position, on the same link.
                    byte[] position = System.Text.Encoding.ASCII.GetBytes(string.Create(
                        System.Globalization.CultureInfo.InvariantCulture,
                        $"1000P,F,{30 + i}.0,{40 + i},2,{300 + i * 9}.5,-1.5,100120,3.9,80,10:11:{12 + i},120.0,{37.2 + i * 0.001:0.0000},-80.4,9,0.1,0.2,0.3,0.001,0.002,9.810,10,20,30,4.10,4.05,0x3,CXON,0.5,42\r\n"));
                    vehicle.Send(position, position.Length, "127.0.0.1", port);
                    Pump(TimeSpan.FromMilliseconds(120));
                }

                byte[] low = System.Text.Encoding.ASCII.GetBytes(
                    "1000P,F,42.0,52,2,408.5,-1.5,100120,3.2,80,10:11:24,120.0,37.2110,-80.4,9,0.1,0.2,0.3,0.001,0.002,9.810,10,20,30,4.10,4.05,0x3,CXON,0.5,42\r\n");
                vehicle.Send(low, low.Length, "127.0.0.1", port);
                Pump(TimeSpan.FromMilliseconds(300));
                Assert.Equal("3.2 V", services.Alarms.Active.Single(alarm => alarm.Key == "limit.pocketqube.VOLTAGE").Reading);

                viewModel.SetViewport(1920, 1032);
                Capture(content, "window-live", 1920, 1032);
                viewModel.SetViewport(1366, 720);
                Capture(content, "window-live-laptop", 1366, 720);
                // No Windows location on the runner, so distance is from the first live fix.
                Assert.True(viewModel.Map.LocationOk || viewModel.Map.DistanceNote == "from first fix");

                // A running flight on a short window: the readiness row goes, "End flight" moves.
                void Frame(int i)
                {
                    vehicle.Send(System.Text.Encoding.ASCII.GetBytes(
                        $"1000C,{i}.0,{i + 10},3,F,420.0,95000,24.0,7.3,130,0x0,ASCENT,CXON\r\n"),
                        "127.0.0.1", port);
                    Pump(TimeSpan.FromMilliseconds(150));
                }

                for (int i = 43; i < 53; i++)
                    Frame(i);
                viewModel.Preflight.ToggleFlightCommand.Execute(null);
                for (int i = 53; i < 60; i++)
                    Frame(i);
                Assert.True(viewModel.Preflight.IsFlightActive, viewModel.Preflight.Status);
                Capture(content, "window-flight-laptop", 1366, 720);

                viewModel.ToggleCommandsCommand.Execute(null);
                var station = (System.Windows.Controls.Primitives.ToggleButton)LogicalTreeHelper.FindLogicalNode(content, "ShowStation")!;
                var readouts = (System.Windows.Controls.Primitives.ToggleButton)LogicalTreeHelper.FindLogicalNode(content, "ChooseReadouts")!;
                station.IsChecked = true;
                readouts.IsChecked = true;
                Frame(60);
                Capture(content, "window-flight-laptop-open", 1366, 720);
                station.IsChecked = false;
                readouts.IsChecked = false;

                // A value chosen from the profile appears as a tile and follows the frames.
                // ...without touching the recording or MQTT of the running flight.
                var publisher = services.Mqtt;
                var logger = services.CsvLogger;
                viewModel.Readouts.Choices.Single(choice => choice.Label == "container PRESSURE").IsChosen = true;
                Assert.Same(publisher, services.Mqtt);
                Assert.Same(logger, services.CsvLogger);
                Frame(61);
                Assert.Equal("95000", viewModel.Readouts.Tiles.Single(tile => tile.Label == "container PRESSURE").Value);
                viewModel.Readouts.Choices.Single(choice => choice.Label == "container PRESSURE").IsChosen = false;
                Assert.Equal(3, viewModel.Readouts.Tiles.Count);

                viewModel.Map.UseVehicleAsStationCommand.Execute(null);
                Assert.True(viewModel.Map.LocationOk);
                Assert.Equal(string.Empty, viewModel.Map.DistanceNote);
                Assert.Equal("0000", viewModel.Map.DistanceText);
                viewModel.ToggleCommandsCommand.Execute(null);

                viewModel.Preflight.ToggleFlightCommand.Execute(null);
                Pump(TimeSpan.FromMilliseconds(300));
                Assert.False(viewModel.Preflight.IsFlightActive);
            }

            viewModel.Serial.ToggleConnectionCommand.Execute(null);
            Pump(TimeSpan.FromMilliseconds(300));

            // The setup drawer: closed by default, open on request, Operate only.
            Assert.False(viewModel.ShowSetup);
            viewModel.ToggleRailCommand.Execute(null);
            Assert.True(viewModel.ShowSetup);
            Capture(content, "window-setup-open", 1366, 720);
            viewModel.ToggleRailCommand.Execute(null);

            // No Windows location on the runner: distance comes from the first live fix.
            // Then the offline map, a saved file behind the Offline layer.
            string mbtiles = MbTilesTests.Create(MapTilerProviderTests.FakeTiles.Tile(), wholeWorld: true);
            services.Save(services.Settings with { OfflineMapPath = mbtiles });
            viewModel.Map.SelectOfflineCommand.Execute(null);
            // The file holds zoom 2 only, so the map goes there by itself.
            Assert.Equal(2, viewModel.Map.Zoom);
            Capture(content, "window-offline-map", 1366, 720);
            Capture(content, "window-offline-map-full", 1920, 1032);
            viewModel.Map.SelectSatelliteCommand.Execute(null);
            viewModel.Map.Zoom = 10;
            Capture(content, "window-after-offline", 1366, 720);
            services.Save(services.Settings with { OfflineMapPath = string.Empty });
            viewModel.ToggleRailCommand.Execute(null);
            viewModel.ShowConfigCommand.Execute(null);
            Capture(new ConfigView { DataContext = viewModel }, "config-laptop", 1366, 610);
            Assert.False(viewModel.ShowSetup);
            viewModel.ShowOperateCommand.Execute(null);
            viewModel.ToggleRailCommand.Execute(null);

            // The editor opened on the stream pack shows its streams and keeps them.
            viewModel.ProfileManager.SelectedEntry = viewModel.ProfileManager.Entries
                .First(entry => entry.Profile?.Streams.Count == 2);
            Pump(TimeSpan.FromMilliseconds(200));
            Assert.True(viewModel.ProfileManager.HasStreams);
            Assert.Contains("\"pocketqube\"", viewModel.ProfileManager.StreamsJson);
            viewModel.ProfileManager.ValidateDraftCommand.Execute(null);
            Assert.Equal("Profile is valid.", viewModel.ProfileManager.Status);
            Capture(new ProfileManagerView { DataContext = viewModel.ProfileManager }, "profile-editor", 900, 1500);

            Capture(new StreamsView { DataContext = viewModel.Streams }, "streams-tall", 1366, 3400);

            Capture(new StreamsView { DataContext = viewModel.Streams }, "streams", 1920, 1080);
            Capture(new StreamsView { DataContext = viewModel.Streams }, "streams-laptop", 1366, 768);
            Capture(new OperateView { DataContext = viewModel }, "operate", 1920, 940);
            Capture(new OperateView { DataContext = viewModel }, "operate-laptop", 1366, 660);
            Capture(new TopBarView { DataContext = viewModel }, "topbar", 1366, 90);
            Capture(new GraphView { DataContext = viewModel.Graph }, "graph", 1366, 660);

            // The dark theme, on views built after the swap.
            app.Resources.MergedDictionaries.RemoveAt(0);
            AddTheme(app, "Themes/OmegaTheme.Dark.xaml");
            Capture(new OperateView { DataContext = viewModel }, "operate-dark", 1920, 900);
            Capture(new SettingsView { DataContext = viewModel.Settings }, "settings-dark", 900, 1000);

            Assert.True(bindingErrors.Messages.Count == 0,
                "Binding errors:\n" + string.Join("\n", bindingErrors.Messages.Distinct().Take(20)));
        }
        finally
        {
            viewModel.Dispose();
            app.Shutdown();

            // This thread never pumps messages. Charts marshal their updates to it from
            // the thread pool and would wait forever, starving the tests that follow;
            // shutting the dispatcher down releases them.
            System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
        }
    }

    private sealed class BindingErrorLog : System.Diagnostics.TraceListener
    {
        public List<string> Messages { get; } = new();

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message) => Messages.Add(message ?? string.Empty);
    }

    /// <summary>Lets queued work and chart updates run for a while.</summary>
    private static void Pump(TimeSpan duration)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = duration };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    /// <summary>
    /// Shows a view in a real window and, when OMEGAGCS_SCREENSHOTS names a folder,
    /// saves what it drew, so layouts can be looked at without a desktop session.
    /// </summary>
    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if ((child as T ?? FindDescendant<T>(child)) is { } found)
                return found;
        }

        return null;
    }

    private static void Capture(FrameworkElement view, string name, int width, int height)
    {
        var host = new Border { Width = width, Height = height, Child = view };
        host.SetResourceReference(Border.BackgroundProperty, "Brush.Bg");
        // A real window passes its text colour down; so must the stand-in.
        host.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Brush.Text");
        // Windows caps a window at the screen size, which on a build machine is small.
        // A canvas lets the view keep the requested size regardless.
        var surface = new Canvas();
        surface.Children.Add(host);
        var window = new Window
        {
            Content = surface,
            Width = 400,
            Height = 300,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
            Left = -10000,
            Top = 0,
        };
        window.Show();

        try
        {
            Pump(TimeSpan.FromSeconds(2));
            Assert.True(view.ActualWidth > 0, $"{name} did not measure.");

            if (Environment.GetEnvironmentVariable("OMEGAGCS_SCREENSHOTS") is not { Length: > 0 } folder)
                return;

            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
                width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(host);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));

            Directory.CreateDirectory(folder);
            using FileStream file = File.Create(Path.Combine(folder, name + ".png"));
            png.Save(file);
        }
        finally
        {
            window.Close();
            host.Child = null;
        }
    }

    private static void AddTheme(Application app, string relativePath)
    {
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri(
                "pack://application:,,,/Omega Ground Control Station;component/" + relativePath,
                UriKind.Absolute),
        });
    }

    private static void AssertView(FrameworkElement view)
    {
        view.Measure(new Size(1600, 900));
        view.Arrange(new Rect(0, 0, 1600, 900));
        view.UpdateLayout();

        Assert.True(view.ActualWidth > 0, $"{view.GetType().Name} did not measure.");
    }

    internal sealed class NoDialogs : IAppDialogs
    {
        public bool Confirm(string message, string title) => true;

        public string? PickFolder(string title) => null;

        public string? PickCsvFile(string title = "Import CSV File") => null;

        public string? SaveFile(string title, string filter, string defaultFileName) => null;
    }
}
