using System.IO;
using System.Windows;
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
    private Mutex? _singleInstance;

    /// <summary>One station per desktop session; a second instance must not share log files.</summary>
    private const string SingleInstanceName = "Local\\OmegaGCS.SingleInstance";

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

        _singleInstance = new Mutex(
            initiallyOwned: true,
            SingleInstanceName,
            out bool createdNew);

        if (!createdNew)
        {
            MessageBox.Show(
                "Omega Ground Control Station is already running.\n\n" +
                "Close the other station before starting a second one; two stations writing " +
                "the same logs and sessions would corrupt the flight record.",
                "Omega GCS",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            Shutdown();
            return;
        }

        try
        {
            _services = new GcsAppServices();
            ApplyTheme(_services.Settings.Theme);

            var dialogs = new WpfAppDialogs();
            var viewModel = new MainViewModel(_services, dialogs);
            _viewModel = viewModel;
            var window = new MainWindow(AppliedTheme == "dark") { DataContext = viewModel };

            MainWindow = window;
            window.Show();

            // Open the saved link once the shell is up; the readiness strip reports the
            // result and auto-reconnect takes over if the first attempt fails.
            GcsAppServices? autoServices = _services;
            _ = Task.Run(() =>
            {
                try
                {
                    autoServices?.StartAutoConnect();
                }
                catch
                {
                    // Link errors are surfaced by the link state and event log.
                }
            });
        }
        catch (Exception ex)
        {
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
        var dark = string.Equals(theme, "dark", StringComparison.OrdinalIgnoreCase);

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
        // View models first (unhook service events), then the services themselves.
        _viewModel?.Dispose();
        _viewModel = null;
        _services?.Dispose();
        _services = null;

        try
        {
            _singleInstance?.ReleaseMutex();
        }
        catch
        {
            // Not the owner (second instance) or already released.
        }

        _singleInstance?.Dispose();
        _singleInstance = null;

        base.OnExit(e);
    }
}
