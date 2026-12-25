using System.Security.Cryptography;
using System.Text;
using Gcs.Core.Storage;
using Gcs.Transport.Links;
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

    private static AppSettingsStore Store(string path) => new(new TestSecretProtector(), path);

    [Fact]
    public void Readout_Choices_And_The_Offline_Map_Survive_A_Restart()
    {
        string path = Temp("appsettings.json");
        Assert.True(Store(path).Save(new AppSettings
        {
            OfflineMapPath = "C:/maps/field.mbtiles",
            Readouts = new Dictionary<string, string[]> { ["CanSat"] = new[] { "voltage", "custom:fuel" } },
        }));

        AppSettings loaded = Store(path).Load();

        Assert.Equal("C:/maps/field.mbtiles", loaded.OfflineMapPath);
        Assert.Equal(new[] { "voltage", "custom:fuel" }, loaded.Readouts["CanSat"]);
    }

    private sealed class TestSecretProtector : ISecretProtector
    {
        private const string Prefix = "test:";

        public string Protect(string plaintext)
            => string.IsNullOrEmpty(plaintext)
                ? string.Empty
                : Prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext));

        public string Unprotect(string stored)
        {
            if (string.IsNullOrEmpty(stored))
                return string.Empty;

            // Legacy plaintext (no marker) still loads, exactly like the DPAPI implementation.
            if (!stored.StartsWith(Prefix, StringComparison.Ordinal))
                return stored;

            try
            {
                return Encoding.UTF8.GetString(Convert.FromBase64String(stored[Prefix.Length..]));
            }
            catch (FormatException ex)
            {
                throw new CryptographicException("Invalid protected value.", ex);
            }
        }
    }

    [Fact]
    public void Missing_File_Returns_Defaults_Without_An_Error()
    {
        var store = Store(Temp("appsettings.json"));

        var settings = store.Load();

        Assert.Null(settings.TeamId);
        Assert.False(settings.Mqtt.Enabled);
        Assert.Null(store.LastError);
    }

    [Fact]
    public void Save_Then_Load_Round_Trips_Every_Field_And_Recovers_The_Password()
    {
        var store = Store(Temp("appsettings.json"));
        var original = new AppSettings
        {
            TeamId = 2723,
            TeamName = "Omega Test Team",
            AutoConnect = true,
            AutoReconnect = false,
            SilentLinkTimeoutSeconds = 42,
            Units = "imperial",
            GcsLatitude = -6.2,
            GcsLongitude = 106.8,
            GeofenceRadiusMeters = 500,
            BackupLink = new LinkOptions
            {
                Kind = LinkOptions.TcpKind,
                TcpHost = "backup.example.org",
                TcpPort = 6000,
            },
            Serial = new SerialPortOptions
            {
                PortName = "COM7",
                BaudRate = 57600,
                NewLine = "\r\n",
                CommandTerminator = "\n",
            },
            Mqtt = new MqttOptions
            {
                Enabled = true,
                Host = "mqtt.example.org",
                Port = 8883,
                UseTls = true,
                Username = "gcs",
                Password = "s3cret!",
                TeamId = 2723,
            },
        };

        Assert.True(store.Save(original), store.LastError);
        var loaded = Store(Temp("appsettings.json")).Load();

        Assert.Equal(2723, loaded.TeamId);
        Assert.Equal("Omega Test Team", loaded.TeamName);
        Assert.True(loaded.AutoConnect);
        Assert.False(loaded.AutoReconnect);
        Assert.Equal(42, loaded.SilentLinkTimeoutSeconds);
        Assert.Equal("imperial", loaded.Units);
        Assert.Equal(-6.2, loaded.GcsLatitude);
        Assert.Equal(106.8, loaded.GcsLongitude);
        Assert.Equal(500, loaded.GeofenceRadiusMeters);
        Assert.NotNull(loaded.BackupLink);
        Assert.Equal(LinkOptions.TcpKind, loaded.BackupLink!.Kind);
        Assert.Equal("backup.example.org", loaded.BackupLink.TcpHost);
        Assert.Equal(6000, loaded.BackupLink.TcpPort);
        Assert.Equal("COM7", loaded.Serial.PortName);
        Assert.Equal(57600, loaded.Serial.BaudRate);
        Assert.Equal("\r\n", loaded.Serial.NewLine);
        Assert.Equal("\n", loaded.Serial.CommandTerminator);
        Assert.True(loaded.Mqtt.Enabled);
        Assert.True(loaded.Mqtt.UseTls);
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
            GcsLatitude = 100,
            GcsLongitude = 200,
            BackupLink = new LinkOptions { Kind = LinkOptions.SerialKind },
            Units = "wat",
            GeofenceRadiusMeters = -1,
            SilentLinkTimeoutSeconds = -2,
        };

        var fixedSettings = settings.Normalized();

        Assert.Null(fixedSettings.TeamId);
        Assert.Null(fixedSettings.Mqtt.TeamId);
        Assert.Null(fixedSettings.GcsLatitude);
        Assert.Null(fixedSettings.GcsLongitude);
        Assert.Null(fixedSettings.BackupLink);
        Assert.Equal("metric", fixedSettings.Units);
        Assert.Equal(0, fixedSettings.GeofenceRadiusMeters);
        Assert.Equal(0, fixedSettings.SilentLinkTimeoutSeconds);
        Assert.Equal(1883, fixedSettings.Mqtt.Port);
        Assert.Equal("broker.hivemq.com", fixedSettings.Mqtt.Host);
        Assert.Equal(115200, fixedSettings.Serial.BaudRate);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 5)]
    [InlineData(15, 15)]
    [InlineData(99_999, 3600)]
    public void The_Silent_Link_Timeout_Is_Clamped_To_A_Useful_Range(
        int configured,
        int expected)
    {
        var settings = new AppSettings { SilentLinkTimeoutSeconds = configured };

        Assert.Equal(expected, settings.Normalized().SilentLinkTimeoutSeconds);
        Assert.Equal(15, new AppSettings().SilentLinkTimeoutSeconds);
    }

    [Fact]
    public void Corrupt_File_Falls_Back_To_Defaults_And_Reports_Why()
    {
        var path = Temp("appsettings.json");
        System.IO.File.WriteAllText(path, "{ this is not json");
        var store = Store(path);

        var settings = store.Load();

        Assert.Null(settings.TeamId);
        Assert.NotNull(store.LastError);
    }

    [Fact]
    public void Theme_Round_Trips_And_Unknown_Values_Fall_Back_To_Light()
    {
        var store = Store(Temp("appsettings.json"));

        Assert.True(store.Save(new AppSettings { Theme = "dark" }), store.LastError);
        Assert.Equal("dark", Store(Temp("appsettings.json")).Load().Theme);

        // A hand-edited or older file can hold anything; only light and dark exist.
        Assert.Equal("light", new AppSettings().Normalized().Theme);
        Assert.Equal("light", new AppSettings { Theme = "solarized" }.Normalized().Theme);
        Assert.Equal("dark", new AppSettings { Theme = " DARK " }.Normalized().Theme);
    }

    [Fact]
    public void Save_Reports_Failure_Instead_Of_Throwing()
    {
        // A plain file used as the parent directory makes every write fail.
        var parent = Temp("not-a-directory");
        System.IO.File.WriteAllText(parent, "x");
        var store = Store(Path.Combine(parent, "appsettings.json"));

        var saved = store.Save(new AppSettings());

        Assert.False(saved);
        Assert.NotNull(store.LastError);
    }

    [Fact]
    public void Default_Path_Sits_Under_The_Writable_Data_Root()
    {
        Assert.Equal(
            Path.Combine(GcsDataPaths.Root, AppSettingsStore.FileName),
            AppSettingsStore.DefaultPath);
        Assert.NotEqual(Path.Combine(AppContext.BaseDirectory, AppSettingsStore.FileName), AppSettingsStore.DefaultPath);
    }

    [Fact]
    public void Save_Encrypts_The_Mqtt_Password_At_Rest()
    {
        var path = Temp("appsettings.json");
        var store = Store(path);

        Assert.True(store.Save(new AppSettings
        {
            Mqtt = new MqttOptions { Password = "s3cret!" },
        }), store.LastError);

        var json = File.ReadAllText(path);
        Assert.DoesNotContain("s3cret!", json);
        Assert.Contains("test:", json);
        Assert.Equal("s3cret!", Store(path).Load().Mqtt.Password);
    }

    [Fact]
    public void Legacy_Plaintext_Password_Loads_And_Is_Migrated_On_The_Next_Save()
    {
        var path = Temp("appsettings.json");
        File.WriteAllText(path, """{"teamId": 7, "mqtt": {"password": "legacy!"}}""");

        var loaded = Store(path).Load();

        Assert.Equal(7, loaded.TeamId);
        Assert.Equal("legacy!", loaded.Mqtt.Password);
        Assert.True(Store(path).Save(loaded));
        Assert.DoesNotContain("legacy!", File.ReadAllText(path));
        Assert.Equal("legacy!", Store(path).Load().Mqtt.Password);
    }

    [Fact]
    public void A_Corrupt_Protected_Password_Clears_Only_The_Secret_And_Reports_It()
    {
        var path = Temp("appsettings.json");
        File.WriteAllText(path, """{"teamId": 42, "mqtt": {"password": "test:%%%"}}""");
        var store = Store(path);

        var loaded = store.Load();

        Assert.Equal(42, loaded.TeamId);
        Assert.Equal(string.Empty, loaded.Mqtt.Password);
        Assert.NotNull(store.LastError);
    }

    [Fact]
    public void Settings_Json_Uses_Camel_Case_And_Omits_The_Derived_Topic()
    {
        var path = Temp("appsettings.json");
        var store = Store(path);

        Assert.True(store.Save(new AppSettings { TeamId = 2722 }), store.LastError);
        var json = File.ReadAllText(path);

        Assert.Contains("\"teamId\": 2722", json);
        // The topic is always derived, never stored: teams/{TeamId}.
        Assert.DoesNotContain("\"topic\"", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_Team_Less_Station_Omits_The_Team_From_The_Stored_Json()
    {
        var path = Temp("appsettings.json");
        var store = Store(path);

        Assert.True(store.Save(new AppSettings()), store.LastError);
        var json = File.ReadAllText(path);

        Assert.DoesNotContain("\"teamId\"", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_Team_Less_Station_Round_Trips_With_The_Neutral_Topic()
    {
        var store = Store(Temp("appsettings.json"));

        Assert.True(store.Save(new AppSettings()), store.LastError);
        var loaded = Store(Temp("appsettings.json")).Load();

        Assert.Null(loaded.TeamId);
        Assert.Null(loaded.EffectiveMqtt.TeamId);
        Assert.Equal("gcs/telemetry", loaded.MqttTopic);
        Assert.Equal("gcs", loaded.EffectiveMqtt.EffectiveClientId);
    }

    [Fact]
    public void A_Configured_Team_Keeps_The_Teams_Topic_And_Client_Id()
    {
        var settings = new AppSettings { TeamId = 2722 };

        Assert.Equal("teams/2722", settings.MqttTopic);
        Assert.Equal("gcs-2722", settings.EffectiveMqtt.EffectiveClientId);
    }

    [Fact]
    public void The_Telemetry_Link_Defaults_To_Serial()
    {
        var link = new AppSettings().Link;

        Assert.Equal(LinkOptions.SerialKind, link.Kind);
        Assert.True(link.IsSerial);
    }

    [Fact]
    public void An_Unknown_Link_Kind_Falls_Back_To_Serial_And_Clamps_The_Endpoints()
    {
        var link = new LinkOptions
        {
            Kind = "  CarrierPigeon ",
            TcpHost = "   ",
            TcpPort = 99999,
            UdpListenPort = -3,
            UdpRemoteHost = " 10.0.0.9 ",
            UdpRemotePort = 70000,
        }.Normalized();

        // Unknown kinds never brick the station: the legacy link takes over.
        Assert.Equal(LinkOptions.SerialKind, link.Kind);
        Assert.True(link.IsSerial);
        Assert.Equal("127.0.0.1", link.TcpHost);
        Assert.Equal(5000, link.TcpPort);
        Assert.Equal(0, link.UdpListenPort);
        Assert.Equal("10.0.0.9", link.UdpRemoteHost);
        Assert.Equal(0, link.UdpRemotePort);
    }

    [Fact]
    public void The_Tcp_Link_Endpoints_Round_Trip_Through_The_Store()
    {
        var store = Store(Temp("appsettings.json"));
        var original = new AppSettings
        {
            Link = new LinkOptions
            {
                Kind = LinkOptions.TcpKind,
                TcpHost = "192.168.1.50",
                TcpPort = 9000,
            },
        };

        Assert.True(store.Save(original), store.LastError);
        var loaded = Store(Temp("appsettings.json")).Load();

        Assert.Equal(LinkOptions.TcpKind, loaded.Link.Kind);
        Assert.False(loaded.Link.IsSerial);
        Assert.Equal("192.168.1.50", loaded.Link.TcpHost);
        Assert.Equal(9000, loaded.Link.TcpPort);
    }

    [Fact]
    public void The_Picked_Mission_Profile_Path_Round_Trips()
    {
        var store = Store(Temp("appsettings.json"));
        var original = new AppSettings
        {
            ProfilePath = Path.Combine(_dir, "profiles", "omega-3pay.json"),
        };

        Assert.True(store.Save(original), store.LastError);
        var loaded = Store(Temp("appsettings.json")).Load();

        Assert.Equal(original.ProfilePath, loaded.ProfilePath);
    }

    [Fact]
    public void A_Blank_Profile_Path_Falls_Back_To_The_Default_Resolution()
    {
        var settings = new AppSettings { ProfilePath = "   " }.Normalized();

        Assert.Null(settings.ProfilePath);
    }
}
