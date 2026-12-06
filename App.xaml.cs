using System.IO;
using System.Windows;
using System.Windows.Threading;
using Gcs.Core.Storage;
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
    private TrayIconService? _tray;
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

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        if (!TryAcquireSingleInstance(e.Args.Contains("--restart", StringComparer.OrdinalIgnoreCase)))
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
            GcsDataPaths.Prepare();
            _services = new GcsAppServices();
            var services = _services;
            ApplyTheme(services.Settings.Theme);

            var dialogs = new WpfAppDialogs();
            var viewModel = new MainViewModel(services, dialogs);
            _viewModel = viewModel;
            var window = new MainWindow(AppliedTheme == "dark") { DataContext = viewModel };

            MainWindow = window;
            window.Show();
            _tray = new TrayIconService(window, viewModel, services);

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
        _tray?.Dispose();
        _tray = null;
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

    /// <summary>
    /// Acquires the station mutex. A restart waits for the previous instance to release
    /// it; a normal launch fails immediately so the operator gets the clear message.
    /// </summary>
    private bool TryAcquireSingleInstance(bool waitForPrevious)
    {
        DateTime deadline = DateTime.UtcNow
            + (waitForPrevious ? TimeSpan.FromSeconds(30) : TimeSpan.Zero);

        while (true)
        {
            try
            {
                var mutex = new Mutex(initiallyOwned: true, SingleInstanceName, out bool createdNew);
                if (createdNew)
                {
                    _singleInstance = mutex;
                    return true;
                }

                mutex.Dispose();
            }
            catch
            {
                // If the OS refuses the named mutex, do not block station startup.
                return true;
            }

            if (DateTime.UtcNow >= deadline)
                return false;

            Thread.Sleep(250);
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)    {
        string? path = WriteCrashReport("UI", e.Exception);

        MessageBox.Show(
            "The station hit an unexpected error and must close.\n\n" +
            (path is null
                ? e.Exception.Message
                : $"A crash report was written to:\n{path}\n\n{e.Exception.Message}"),
            "Omega GCS",
            MessageBoxButton.OK,
            MessageBoxImage.Error);

        // Leave Handled false: a station that has lost its UI thread is not trusted to
        // keep driving a link.
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        => WriteCrashReport("background", e.ExceptionObject as Exception);

    private static string? WriteCrashReport(string source, Exception? exception)
    {
        try
        {
            string directory = GcsDataPaths.CrashDirectory;
            Directory.CreateDirectory(directory);

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", System.Globalization.CultureInfo.InvariantCulture);
            string path = Path.Combine(directory, $"CRASH_{stamp}_{source}.txt");

            File.WriteAllText(
                path,
                $"Omega Ground Control Station crash report\n" +
                $"When    : {DateTimeOffset.Now:O}\n" +
                $"Source  : {source}\n" +
                $"Version : {typeof(App).Assembly.GetName().Version}\n" +
                $"OS      : {Environment.OSVersion}\n" +
                $"Runtime : {Environment.Version}\n\n" +
                (exception?.ToString() ?? "Unknown exception."),
                System.Text.Encoding.UTF8);

            return path;
        }
        catch
        {
            return null;
        }
    }
}
