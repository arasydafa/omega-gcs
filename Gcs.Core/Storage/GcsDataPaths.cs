namespace Gcs.Core.Storage;

/// <summary>
/// Resolves and prepares the writable station data root. Binaries may live under
/// Program Files, where a non-elevated process cannot write; settings, flight logs,
/// routes and crash reports therefore live under the operator's local application data.
///
/// The root can be overridden with the <c>OMEGAGCS_DATA_DIR</c> environment variable
/// (portable installs, tests or a field USB drive). A first run migrates the old
/// app-directory settings and, when possible, moves the legacy LogDataFile folder so
/// existing sessions stay visible in the logbook.
/// </summary>
public static class GcsDataPaths
{
    /// <summary>Folder name under LocalAppData / XDG data home.</summary>
    public const string AppFolderName = "OmegaGCS";

    /// <summary>Legacy data folder name kept for migration and compatibility.</summary>
    public const string LogDataFolderName = "LogDataFile";

    /// <summary>Set this environment variable to choose an explicit data root.</summary>
    public const string OverrideEnvironmentVariable = "OMEGAGCS_DATA_DIR";

    private static readonly object Gate = new();
    private static string? _root;
    private static bool _prepared;
    private static string? _lastWarning;

    /// <summary>Absolute station data root (created by <see cref="Prepare"/>).</summary>
    public static string Root => _root ??= ResolveRoot();

    /// <summary>Settings file shared by every station component.</summary>
    public static string SettingsFile => Path.Combine(Root, "appsettings.json");

    /// <summary>Folder holding CSV logs, raw captures, sessions, events and crash reports.</summary>
    public static string LogDataDirectory => Path.Combine(Root, LogDataFolderName);

    public static string SessionsDirectory => Path.Combine(LogDataDirectory, "Sessions");

    public static string EventsDirectory => Path.Combine(LogDataDirectory, "Events");

    public static string RawDirectory => Path.Combine(LogDataDirectory, "Raw");

    public static string CrashDirectory => Path.Combine(LogDataDirectory, "Crash");

    public static string RoutesDirectory => Path.Combine(LogDataDirectory, "Routes");

    /// <summary>Persistent GMap tile cache; available offline after a pre-cache run.</summary>
    public static string MapCacheDirectory => Path.Combine(Root, "MapCache");

    /// <summary>Operator reference route (planning aid, never uplinked).</summary>
    public static string RouteFile => Path.Combine(RoutesDirectory, "reference-route.json");

    /// <summary>Migration or folder-creation problem; null when everything worked.</summary>
    public static string? LastWarning
    {
        get
        {
            lock (Gate)
            {
                return _lastWarning;
            }
        }
    }

    /// <summary>
    /// Resolves the data root without touching disk. <paramref name="overrideDirectory"/>
    /// wins over the environment variable, which wins over the platform default.
    /// </summary>
    public static string ResolveRoot(string? overrideDirectory = null)
    {
        string? configured = overrideDirectory;
        if (string.IsNullOrWhiteSpace(configured))
            configured = Environment.GetEnvironmentVariable(OverrideEnvironmentVariable);

        if (!string.IsNullOrWhiteSpace(configured))
        {
            string expanded = Environment.ExpandEnvironmentVariables(configured.Trim());
            return Path.GetFullPath(expanded);
        }

        if (OperatingSystem.IsWindows())
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
                return Path.Combine(localAppData, AppFolderName);
        }
        else
        {
            string? xdgDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (!string.IsNullOrWhiteSpace(xdgDataHome))
                return Path.GetFullPath(Path.Combine(xdgDataHome, AppFolderName));

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(home))
                return Path.Combine(home, ".local", "share", AppFolderName);
        }

        // Last resort: keep the station usable even on an exotic host.
        return Path.Combine(AppContext.BaseDirectory, "UserData");
    }

    /// <summary>
    /// Creates the data root and performs the one-time legacy migration. Safe to call
    /// repeatedly; the work happens once per process.
    /// </summary>
    public static void Prepare()
    {
        lock (Gate)
        {
            if (_prepared)
                return;

            _prepared = true;

            try
            {
                Directory.CreateDirectory(Root);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                _lastWarning = $"Cannot create the station data folder '{Root}': {ex.Message}";
                return;
            }

            // An explicit root is a deliberate choice (portable/test/field media);
            // never move data out of the install directory in that case.
            bool overridden = !string.IsNullOrWhiteSpace(
                Environment.GetEnvironmentVariable(OverrideEnvironmentVariable));
            if (overridden)
                return;

            LegacyDataMigration migration = MigrateLegacyData(Root, AppContext.BaseDirectory);
            if (migration.Warnings.Count > 0)
                _lastWarning = string.Join(" ", migration.Warnings);
        }
    }

    /// <summary>
    /// One-time migration from an app-directory layout. Settings are copied (small and
    /// safe); the legacy LogDataFile folder is moved when that is possible so the
    /// logbook keeps every session. If moving fails (permissions or a different
    /// volume), the archive is left in place and only the small route file is copied;
    /// startup never blocks on a multi-gigabyte copy.
    /// </summary>
    public static LegacyDataMigration MigrateLegacyData(string dataRoot, string legacyBaseDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(legacyBaseDirectory);

        var warnings = new List<string>();
        bool settingsMigrated = false;
        bool logsMigrated = false;

        if (SamePath(dataRoot, legacyBaseDirectory))
            return new LegacyDataMigration(false, false, warnings);

        string legacySettings = Path.Combine(legacyBaseDirectory, "appsettings.json");
        string newSettings = Path.Combine(dataRoot, "appsettings.json");

        if (File.Exists(legacySettings) && !File.Exists(newSettings))
        {
            try
            {
                Directory.CreateDirectory(dataRoot);
                File.Copy(legacySettings, newSettings, overwrite: false);
                settingsMigrated = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                warnings.Add($"Could not migrate appsettings.json: {ex.Message}");
            }
        }

        string legacyLogs = Path.Combine(legacyBaseDirectory, LogDataFolderName);
        string newLogs = Path.Combine(dataRoot, LogDataFolderName);

        if (Directory.Exists(legacyLogs) && !Directory.Exists(newLogs))
        {
            try
            {
                Directory.CreateDirectory(dataRoot);
                Directory.Move(legacyLogs, newLogs);
                logsMigrated = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                warnings.Add(
                    $"Existing flight data was left at '{legacyLogs}' ({ex.Message}). " +
                    $"Move it to '{newLogs}' to show it in the logbook.");

                // Routes are tiny and operator-authored; losing them would be a real loss.
                string legacyRoutes = Path.Combine(legacyLogs, "Routes");
                string newRoutes = Path.Combine(newLogs, "Routes");
                if (Directory.Exists(legacyRoutes) && !Directory.Exists(newRoutes))
                {
                    try
                    {
                        CopyDirectory(legacyRoutes, newRoutes);
                    }
                    catch (Exception copyError) when (copyError is IOException or UnauthorizedAccessException or NotSupportedException)
                    {
                        warnings.Add($"Could not migrate the reference route: {copyError.Message}");
                    }
                }
            }
        }

        return new LegacyDataMigration(settingsMigrated, logsMigrated, warnings);
    }

    private static bool SamePath(string first, string second)
    {
        string a = Path.TrimEndingDirectorySeparator(Path.GetFullPath(first));
        string b = Path.TrimEndingDirectorySeparator(Path.GetFullPath(second));
        return string.Equals(a, b, OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal);
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);

        foreach (string file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: false);

        foreach (string directory in Directory.EnumerateDirectories(source))
        {
            var info = new DirectoryInfo(directory);
            if (info.LinkTarget is not null)
                continue;

            CopyDirectory(directory, Path.Combine(destination, info.Name));
        }
    }
}

/// <summary>What the one-time legacy migration moved and what it could not move.</summary>
public sealed record LegacyDataMigration(
    bool SettingsMigrated,
    bool LogsMigrated,
    IReadOnlyList<string> Warnings);
