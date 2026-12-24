using System.IO;
using Gcs.Core.Parsing;
using Gcs.Core.Profile;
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

        Assert.True(thread.Join(TimeSpan.FromSeconds(90)), "UI smoke test timed out.");
        Assert.Null(failure);
    }

    private static void Run()
    {
        var app = new Application
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown,
        };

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

            // The shipped CanSat pack, installed next to the app, drawn with a frame in it.
            var loader = new ProfileLoader();
            MissionProfile? pack = loader.FromJson(File.ReadAllText(
                Path.Combine(AppContext.BaseDirectory, ProfileCatalog.FolderName, "cansat-2027.json")));
            Assert.True(pack is not null, loader.LastError);
            Assert.True(services.ApplyProfile(pack!, null));

            var parser = new TelemetryParser(pack!.ToParserOptions(), pack.ToTelemetrySchema());
            viewModel.Streams.Apply(parser.Parse(
                "1000C,12.3,7,2,F,101.5,100100,25.1,7.4,120,0x0,ASCENT,CXON").Packet!);

            StreamCard container = viewModel.Streams.Streams[0];
            Assert.Equal(101.5, container.Charts.Single(chart => chart.Title == "ALTITUDE (m)").Points[0].Y);
            AssertView(new StreamsView { DataContext = viewModel.Streams });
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

    private sealed class NoDialogs : IAppDialogs
    {
        public bool Confirm(string message, string title) => true;

        public string? PickCsvFile(string title = "Import CSV File") => null;

        public string? SaveFile(string title, string filter, string defaultFileName) => null;
    }
}
