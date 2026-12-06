using Gcs.Core.Storage;

namespace Gcs.Tests;

public sealed class DataPathsTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "gcs-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // Temp files are best-effort.
        }
    }

    [Fact]
    public void An_Explicit_Override_Wins_And_Is_Absolute()
    {
        string target = Path.Combine(_root, "portable");

        string resolved = GcsDataPaths.ResolveRoot(target);

        Assert.Equal(Path.GetFullPath(target), resolved);
        Assert.True(Path.IsPathRooted(resolved));
    }

    [Fact]
    public void Migration_Copies_Settings_And_Moves_The_Legacy_Archive()
    {
        string legacy = Path.Combine(_root, "app");
        string data = Path.Combine(_root, "data");
        Directory.CreateDirectory(Path.Combine(legacy, "LogDataFile", "Sessions", "SESSION_1"));
        File.WriteAllText(Path.Combine(legacy, "appsettings.json"), "{\"theme\":\"dark\"}");
        File.WriteAllText(
            Path.Combine(legacy, "LogDataFile", "Sessions", "SESSION_1", "session.json"),
            "{}");

        LegacyDataMigration result = GcsDataPaths.MigrateLegacyData(data, legacy);

        Assert.True(result.SettingsMigrated);
        Assert.True(result.LogsMigrated);
        Assert.Empty(result.Warnings);
        Assert.Equal("{\"theme\":\"dark\"}", File.ReadAllText(Path.Combine(data, "appsettings.json")));
        Assert.True(File.Exists(Path.Combine(data, "LogDataFile", "Sessions", "SESSION_1", "session.json")));
        Assert.False(Directory.Exists(Path.Combine(legacy, "LogDataFile")));
    }

    [Fact]
    public void Migration_Never_Overwrites_The_Newer_Settings_Or_Logs()
    {
        string legacy = Path.Combine(_root, "app");
        string data = Path.Combine(_root, "data");
        Directory.CreateDirectory(Path.Combine(legacy, "LogDataFile"));
        Directory.CreateDirectory(Path.Combine(data, "LogDataFile"));
        File.WriteAllText(Path.Combine(legacy, "appsettings.json"), "old");
        File.WriteAllText(Path.Combine(data, "appsettings.json"), "new");
        File.WriteAllText(Path.Combine(legacy, "LogDataFile", "old.csv"), "old");
        File.WriteAllText(Path.Combine(data, "LogDataFile", "new.csv"), "new");

        LegacyDataMigration result = GcsDataPaths.MigrateLegacyData(data, legacy);

        Assert.False(result.SettingsMigrated);
        Assert.False(result.LogsMigrated);
        Assert.Equal("new", File.ReadAllText(Path.Combine(data, "appsettings.json")));
        Assert.True(File.Exists(Path.Combine(data, "LogDataFile", "new.csv")));
        Assert.True(File.Exists(Path.Combine(legacy, "LogDataFile", "old.csv")));
    }

    [Fact]
    public void The_Same_Legacy_And_Data_Root_Is_Left_Alone()
    {
        Directory.CreateDirectory(Path.Combine(_root, "LogDataFile"));
        File.WriteAllText(Path.Combine(_root, "appsettings.json"), "same");

        LegacyDataMigration result = GcsDataPaths.MigrateLegacyData(_root, _root);

        Assert.False(result.SettingsMigrated);
        Assert.False(result.LogsMigrated);
        Assert.Empty(result.Warnings);
        Assert.True(File.Exists(Path.Combine(_root, "appsettings.json")));
    }

    [Fact]
    public void Every_Station_Path_Is_Under_The_Resolved_Root()
    {
        string root = GcsDataPaths.Root;

        Assert.Equal(Path.Combine(root, "appsettings.json"), GcsDataPaths.SettingsFile);
        Assert.StartsWith(root, GcsDataPaths.LogDataDirectory);
        Assert.StartsWith(root, GcsDataPaths.SessionsDirectory);
        Assert.StartsWith(root, GcsDataPaths.EventsDirectory);
        Assert.StartsWith(root, GcsDataPaths.RawDirectory);
        Assert.StartsWith(root, GcsDataPaths.CrashDirectory);
        Assert.StartsWith(root, GcsDataPaths.RouteFile);
        Assert.StartsWith(root, GcsDataPaths.MapCacheDirectory);
    }
}
