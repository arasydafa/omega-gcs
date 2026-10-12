using Gcs.Transport.Mqtt;
using Gcs.Transport.Serial;
using Gcs.Transport.Settings;

namespace Gcs.Tests;

/// <summary>
/// appsettings.json persistence: round-trip fidelity, topic derivation, and the
/// never-throw contract the UI relies on (missing/corrupt/unwritable file).
/// </summary>
public class SettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gcs-tests", Guid.NewGuid().ToString("N"));

    public SettingsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // Temp files are best-effort.
        }
    }

    private string Temp(string name) => Path.Combine(_dir, name);

    [Fact]
    public void Missing_File_Returns_Defaults_Without_An_Error()
    {
        var store = new AppSettingsStore(Temp("appsettings.json"));

        var settings = store.Load();

        Assert.Equal(2722, settings.TeamId);
        Assert.False(settings.Mqtt.Enabled);
        Assert.Null(store.LastError);
    }

    [Fact]
    public void Save_Then_Load_Round_Trips_Every_Field_Including_The_Password()
    {
        var store = new AppSettingsStore(Temp("appsettings.json"));
        var original = new AppSettings
        {
            TeamId = 2723,
            TeamName = "Omega Test Team",
            Serial = new SerialPortOptions { PortName = "COM7", BaudRate = 57600 },
            Mqtt = new MqttOptions
            {
                Enabled = true,
                Host = "mqtt.example.org",
                Port = 8883,
                Username = "gcs",
                Password = "s3cret!",
                TeamId = 2723,
            },
        };

        Assert.True(store.Save(original), store.LastError);
        var loaded = new AppSettingsStore(Temp("appsettings.json")).Load();

        Assert.Equal(2723, loaded.TeamId);
        Assert.Equal("Omega Test Team", loaded.TeamName);
        Assert.Equal("COM7", loaded.Serial.PortName);
        Assert.Equal(57600, loaded.Serial.BaudRate);
        Assert.True(loaded.Mqtt.Enabled);
        Assert.Equal("mqtt.example.org", loaded.Mqtt.Host);
        Assert.Equal(8883, loaded.Mqtt.Port);
        Assert.Equal("gcs", loaded.Mqtt.Username);
        Assert.Equal("s3cret!", loaded.Mqtt.Password);
        Assert.Equal("teams/2723", loaded.MqttTopic);
    }

    [Fact]
    public void TeamId_In_AppSettings_Wins_Over_The_One_Nested_In_Mqtt()
    {
        var settings = new AppSettings { TeamId = 9001, Mqtt = new MqttOptions { TeamId = 1 } };

        Assert.Equal(9001, settings.EffectiveMqtt.TeamId);
        Assert.Equal("teams/9001", settings.MqttTopic);
    }

    [Fact]
    public void Normalized_Fixes_Out_Of_Range_Values_Instead_Of_Failing()
    {
        var settings = new AppSettings
        {
            TeamId = -5,
            Mqtt = new MqttOptions { Port = 0, Host = "   " },
            Serial = new SerialPortOptions { BaudRate = 12345 },
        };

        var fixedSettings = settings.Normalized();

        Assert.Equal(2722, fixedSettings.TeamId);
        Assert.Equal(2722, fixedSettings.Mqtt.TeamId);
        Assert.Equal(1883, fixedSettings.Mqtt.Port);
        Assert.Equal("broker.hivemq.com", fixedSettings.Mqtt.Host);
        Assert.Equal(115200, fixedSettings.Serial.BaudRate);
    }

    [Fact]
    public void Corrupt_File_Falls_Back_To_Defaults_And_Reports_Why()
    {
        var path = Temp("appsettings.json");
        System.IO.File.WriteAllText(path, "{ this is not json");
        var store = new AppSettingsStore(path);

        var settings = store.Load();

        Assert.Equal(2722, settings.TeamId);
        Assert.NotNull(store.LastError);
    }

    [Fact]
    public void Save_Reports_Failure_Instead_Of_Throwing()
    {
        // A plain file used as the parent directory makes every write fail.
        var parent = Temp("not-a-directory");
        System.IO.File.WriteAllText(parent, "x");
        var store = new AppSettingsStore(Path.Combine(parent, "appsettings.json"));

        var saved = store.Save(new AppSettings());

        Assert.False(saved);
        Assert.NotNull(store.LastError);
    }

    [Fact]
    public void Default_Path_Sits_Next_To_The_Executable()
    {
        Assert.Equal(
            Path.Combine(AppContext.BaseDirectory, AppSettingsStore.FileName),
            AppSettingsStore.DefaultPath);
    }

    [Fact]
    public void Settings_Json_Uses_Camel_Case_And_Keeps_Password_In_Plaintext()
    {
        var json = new AppSettings { Mqtt = new MqttOptions { Password = "pw" } }.ToJson();

        Assert.Contains("\"teamId\"", json);
        Assert.Contains("\"password\": \"pw\"", json);
        // The topic is always derived, never stored: teams/{TeamId}.
        Assert.DoesNotContain("\"topic\"", json, StringComparison.OrdinalIgnoreCase);
    }
}
