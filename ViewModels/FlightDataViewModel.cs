using Gcs.Core.Parsing;
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Gcs.Core.Geo;
using Gcs.Core.Health;
using Gcs.Core.Navigation;
using Gcs.Core.Models;
using Gcs.Core.Profile;
using Gcs.Core.Units;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// Operate workspace: every live card (voltage, container count, temperature, altitude incl.
/// running maximum, GPS) plus one card per payload the mission profile declares, with the
/// released R/N chips.
///
/// Formatting mirrors legacy ShowTelemetryData (Form1.cs L1402-1489): altitude 000.0,
/// voltage 0.00, temperature 00.0, packet counts 0000, sats 00 - but rendered with the
/// invariant culture (the base GUI corrupted these numbers on comma-decimal locales).
///
/// Topology: the payload cards are built once from the profile (0..N), never hard-coded —
/// "1 container only", "container + 1 payload" and "container + N payloads" are the same
/// code path.
/// </summary>
public sealed partial class FlightDataViewModel : ObservableObject
{
    private readonly GcsAppServices _services;
    private readonly HashSet<string> _activeLimitAlarmKeys = new(StringComparer.Ordinal);
    private double _maxAltitude;
    private readonly VerticalRate _rate = new();

    [ObservableProperty]
    private string verticalRateText = string.Empty;
    private double _altitude;
    private double _temperature;
    private double _gpsAltitude = double.NaN;
    private bool _hasFrame;

    public FlightDataViewModel(GcsAppServices services, FlightState state)
    {
        _services = services;
        State = state;
        _services.FrameAccepted += OnFrameAccepted;
        _services.StreamFrameAccepted += OnStreamFrame;
        _services.ProfileChanged += OnProfileChanged;
        _services.UnitsChanged += OnUnitsChanged;

        Payloads = BuildPayloadCards(services);
    }

    public FlightState State { get; }

    /// <summary>One card per payload block declared by the mission profile, in profile order.</summary>
    public ObservableCollection<PayloadCardViewModel> Payloads { get; }

    // ----- container ------------------------------------------------------

    [ObservableProperty]
    private string voltageValue = "—";

    [ObservableProperty]
    private string containerPacketCount = "—";

    [ObservableProperty]
    private string temperatureValue = "—";

    [ObservableProperty]
    private string altitudeValue = "—";

    [ObservableProperty]
    private string altitudeMaxValue = "—";

    [ObservableProperty]
    private string altitudeUnit = "m";

    [ObservableProperty]
    private string temperatureUnit = "°C";

    [ObservableProperty]
    private string gpsAltitudeUnit = "m";

    // ----- GPS ------------------------------------------------------------

    [ObservableProperty]
    private string gpsLatitude = "—";

    [ObservableProperty]
    private string gpsLongitude = "—";

    [ObservableProperty]
    private string gpsTime = "—";

    [ObservableProperty]
    private string gpsAltitude = "—";

    [ObservableProperty]
    private string gpsSatellites = "—";

    // ----- limit alarms --------------------------------------------------
    // Profile limits (FieldLimit) colour a readout when its latest reading leaves
    // the declared min..max band: "ok" (default, keeps the normal foreground),
    // "warn" or "danger". The Max. Altitude tile is deliberately exempt — it is a
    // historical high-water mark, not a live reading.

    [ObservableProperty]
    private string altitudeSeverity = FieldLimits.OkSeverity;

    [ObservableProperty]
    private string voltageSeverity = FieldLimits.OkSeverity;

    [ObservableProperty]
    private string temperatureSeverity = FieldLimits.OkSeverity;

    [ObservableProperty]
    private string containerPacketCountSeverity = FieldLimits.OkSeverity;

    [ObservableProperty]
    private string gpsLatitudeSeverity = FieldLimits.OkSeverity;

    [ObservableProperty]
    private string gpsLongitudeSeverity = FieldLimits.OkSeverity;

    [ObservableProperty]
    private string gpsAltitudeSeverity = FieldLimits.OkSeverity;

    [ObservableProperty]
    private string gpsSatellitesSeverity = FieldLimits.OkSeverity;

    // ----- updates --------------------------------------------------------

    /// <summary>
    /// Builds the payload cards from the profile. The release chip only exists for the
    /// payloads whose R/N flag the container wire actually carries (the canonical format
    /// knows sp1Released / sp2Released for the first two payloads; anything beyond that
    /// has no release state on the wire, so the chip stays hidden).
    /// </summary>
    private static ObservableCollection<PayloadCardViewModel> BuildPayloadCards(GcsAppServices services)
    {
        var cards = new ObservableCollection<PayloadCardViewModel>();
        var schema = services.Parser.Schema;

        for (int i = 0; i < services.Profile.Payloads.Count; i++)
        {
            bool hasReleaseFlag = i switch
            {
                0 => schema.HasContainerField("sp1Released"),
                1 => schema.HasContainerField("sp2Released"),
                _ => false,
            };

            cards.Add(new PayloadCardViewModel(
                services.Profile.Payloads[i].Name,
                services.Profile.Payloads[i].DisplayLabel(i),
                hasReleaseFlag,
                services.UnitSystem));
        }

        return cards;
    }

    /// <summary>
    /// The operator swapped the mission profile live: the card row follows the new
    /// payload block list (count, labels, release-chip availability) in place — cards
    /// keep showing their last values until fresh frames overwrite them.
    /// </summary>
    private void OnProfileChanged(object? sender, EventArgs e)
    {
        var cards = BuildPayloadCards(_services);

        Payloads.Clear();
        foreach (var card in cards)
            Payloads.Add(card);

        // The new limits apply from the next frame; stale colours would otherwise
        // linger on a station that is not currently receiving telemetry.
        ResetSeverities();
    }

    private void OnFrameAccepted(object? sender, TelemetryPacket packet)
    {
        // Serial reader and replay timer raise this on background threads.
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => Apply(packet));
    }

    private void OnStreamFrame(object? sender, TelemetryPacket packet)
    {
        // The primary stream is handled with the rest of its frame.
        if (packet.IsPrimary)
            return;

        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (packet.SuppliesPosition)
                ShowPosition(packet);

            if (packet.Origin == TelemetryOrigin.Link)
                PublishLimitAlarms(FieldLimits.Evaluate(_services.Profile.Limits, packet), packet.Stream);
        });
    }

    /// <summary>The GPS card, from whichever stream reports the position.</summary>
    private void ShowPosition(TelemetryPacket packet)
    {
        ContainerTelemetry container = packet.Container;
        bool hasFix = GeoDistance.HasFix(container.Latitude, container.Longitude);
        GpsLatitude = hasFix ? F(container.Latitude, "0.0000") : "—";
        GpsLongitude = hasFix ? F(container.Longitude, "000.0000") : "—";
        GpsTime = container.GpsTime;
        _gpsAltitude = packet.Has(FieldRoles.GpsAltitude) ? container.GpsAltitude : double.NaN;
        GpsAltitude = double.IsNaN(_gpsAltitude)
            ? "—" : Units.FormatAltitude(_gpsAltitude, _services.UnitSystem);
        GpsSatellites = packet.Has(FieldRoles.Satellites) ? F(container.GpsSatellites, "00") : "—";
    }

    private void Apply(TelemetryPacket packet)
    {
        if (packet.Container is { } container)
        {
            _altitude = container.Altitude;
            _temperature = container.Temperature;
            _hasFrame = true;

            VoltageValue = packet.Has(FieldRoles.Voltage) ? F(container.Voltage, "0.00") : "—";
            ContainerPacketCount = packet.Has(FieldRoles.PacketCount) ? F(container.PacketCount, "0000") : "—";
            TemperatureValue = packet.Has(FieldRoles.Temperature)
                ? Units.FormatTemperature(_temperature, _services.UnitSystem) : "—";
            AltitudeValue = packet.Has(FieldRoles.Altitude)
                ? Units.FormatAltitude(_altitude, _services.UnitSystem) : "—";

            double? rate = packet.Has(FieldRoles.Altitude)
                ? _rate.Add(container.MissionTime, container.Altitude)
                : null;
            VerticalRateText = rate is { } metres
                ? string.Create(CultureInfo.InvariantCulture,
                    $"{Units.Altitude(metres, _services.UnitSystem):+0.0;-0.0;0.0} {Units.AltitudeUnit(_services.UnitSystem)}/s")
                : string.Empty;

            if (packet.Has(FieldRoles.Altitude) && _altitude > _maxAltitude)
            {
                _maxAltitude = _altitude;
                AltitudeMaxValue = Units.FormatAltitude(_maxAltitude, _services.UnitSystem);
            }

            // When another stream reports position, this frame must not blank it.
            if (packet.SuppliesPosition || _services.Profile.PositionStream() is null)
                ShowPosition(packet);

            ApplyReleased(Payloads, 0, container.Sp1Released);
            ApplyReleased(Payloads, 1, container.Sp2Released);

            // Shared chips (mission clock, software state, CMD echo, flight/simulation).
            // Replay frames are allowed to show history, not to claim the station chips.
            State.ApplyContainer(container, packet.Origin == TelemetryOrigin.Replay);
        }

        for (int i = 0; i < Payloads.Count && i < packet.Payloads.Count; i++)
        {
            PayloadCardViewModel card = Payloads[i];
            card.Apply(packet.Payloads[i], _services.UnitSystem);
        }

        UpdateUnitLabels();
        ApplyLimits(packet);
    }

    private void OnUnitsChanged(object? sender, EventArgs e)
        => System.Windows.Application.Current?.Dispatcher.BeginInvoke(ApplyUnits);

    private void ApplyUnits()
    {
        UpdateUnitLabels();

        if (_hasFrame)
        {
            AltitudeValue = Units.FormatAltitude(_altitude, _services.UnitSystem);
            AltitudeMaxValue = Units.FormatAltitude(_maxAltitude, _services.UnitSystem);
            TemperatureValue = Units.FormatTemperature(_temperature, _services.UnitSystem);
            GpsAltitude = double.IsNaN(_gpsAltitude)
                ? "—" : Units.FormatAltitude(_gpsAltitude, _services.UnitSystem);
        }

        foreach (PayloadCardViewModel card in Payloads)
            card.ApplyUnits(_services.UnitSystem);
    }

    private void UpdateUnitLabels()
    {
        AltitudeUnit = Units.AltitudeUnit(_services.UnitSystem);
        TemperatureUnit = Units.TemperatureUnit(_services.UnitSystem);
        GpsAltitudeUnit = AltitudeUnit;
    }

    /// <summary>
    /// Colours every readout whose field carries a breached profile limit. Each surface
    /// is one linear lookup over the (few) alarms of this frame, and an untouched
    /// surface keeps its previous severity until the next frame or a profile change.
    /// </summary>
    private void ApplyLimits(TelemetryPacket packet)
    {
        IReadOnlyList<LimitAlarm> alarms =
            FieldLimits.Evaluate(_services.Profile.Limits, packet);

        // A stream names its own columns, so a readout finds its limit through the role.
        StreamDefinition? stream = _services.Profile.Streams.FirstOrDefault(s => s.Name == packet.Stream);
        string Severity(string field, string role)
            => stream is null
                ? SeverityOf(alarms, "container", field)
                : SeverityOf(alarms, stream.Name,
                    stream.Fields.FirstOrDefault(column => column.Role == role)?.Name ?? string.Empty);

        AltitudeSeverity = Severity("altitude", FieldRoles.Altitude);
        VoltageSeverity = Severity("voltage", FieldRoles.Voltage);
        TemperatureSeverity = Severity("temperature", FieldRoles.Temperature);
        ContainerPacketCountSeverity = Severity("packetCount", FieldRoles.PacketCount);
        GpsLatitudeSeverity = Severity("latitude", FieldRoles.Latitude);
        GpsLongitudeSeverity = Severity("longitude", FieldRoles.Longitude);
        GpsAltitudeSeverity = Severity("gpsAltitude", FieldRoles.GpsAltitude);
        GpsSatellitesSeverity = Severity("gpsSatellites", FieldRoles.Satellites);

        foreach (PayloadCardViewModel card in Payloads)
            card.ApplyLimits(alarms);

        if (packet.Origin == TelemetryOrigin.Link)
            PublishLimitAlarms(alarms, packet.Stream);
    }

    /// <summary>
    /// Mirrors the limit alarms into the station alarm registry so a breach is visible
    /// from every workspace, not only as a coloured tile on Operate. Replay frames keep
    /// their colours but never raise live alarms.
    /// </summary>
    private void PublishLimitAlarms(IReadOnlyList<LimitAlarm> alarms, string? stream)
    {
        var current = new HashSet<string>(StringComparer.Ordinal);

        foreach (LimitAlarm alarm in alarms)
        {
            string key = $"limit.{alarm.Scope}.{alarm.Field}";
            current.Add(key);

            string scope = Humanize(alarm.Scope);
            string field = Humanize(alarm.Field);
            string range = RangeFor(alarm.Scope, alarm.Field);

            _services.Alarms.Raise(
                key,
                string.Equals(alarm.Severity, "danger", StringComparison.OrdinalIgnoreCase)
                    ? AlarmSeverity.Danger
                    : AlarmSeverity.Warning,
                $"LIMIT · {scope} {field}",
                $"Outside {range}",
                reading: alarm.Value.ToString("0.##", CultureInfo.InvariantCulture) + UnitOf(alarm.Scope, alarm.Field));
        }

        // One stream's frame says nothing about another stream's alarms.
        string prefix = stream is null ? "limit." : $"limit.{stream}.";
        string[] cleared = _activeLimitAlarmKeys
            .Where(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !current.Contains(key))
            .ToArray();

        foreach (string stale in cleared)
        {
            _services.Alarms.Clear(stale);
            _activeLimitAlarmKeys.Remove(stale);
        }

        _activeLimitAlarmKeys.UnionWith(current);
    }

    private string RangeFor(string scope, string field)
    {
        FieldLimit? limit = _services.Profile.Limits.FirstOrDefault(entry =>
            string.Equals(entry.Scope, scope, StringComparison.OrdinalIgnoreCase)
            && string.Equals(entry.Field, field, StringComparison.OrdinalIgnoreCase));

        if (limit is null)
            return "the configured limit";

        string unit = UnitOf(scope, field);
        if (limit is { Min: double min, Max: double max })
            return $"{min.ToString("0.##", CultureInfo.InvariantCulture)}{unit} – {max.ToString("0.##", CultureInfo.InvariantCulture)}{unit}";

        if (limit.Min is double lower)
            return $"≥ {lower.ToString("0.##", CultureInfo.InvariantCulture)}{unit}";

        if (limit.Max is double upper)
            return $"≤ {upper.ToString("0.##", CultureInfo.InvariantCulture)}{unit}";

        return "the configured limit";
    }

    /// <summary>The unit a stream declares for its column, else the canonical one.</summary>
    private string UnitOf(string scope, string field)
    {
        StreamField? column = _services.Profile.Streams
            .FirstOrDefault(stream => string.Equals(stream.Name, scope, StringComparison.OrdinalIgnoreCase))
            ?.Fields.FirstOrDefault(entry => string.Equals(entry.Name, field, StringComparison.OrdinalIgnoreCase));

        return column is { Unit.Length: > 0 } ? " " + column.Unit : UnitFor(field);
    }

    private static string UnitFor(string field) => field switch
    {
        "temperature" => " °C",
        "voltage" => " V",
        "altitude" or "gpsAltitude" => " m",
        "rotationRate" => " rpm",
        _ => string.Empty,
    };

    private static string Humanize(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "—";

        string first = char.ToUpperInvariant(value[0]).ToString();
        return value.Length == 1 ? first : first + value[1..];
    }

    /// <summary>Severity of the scope+field pair, or "ok" when nothing was breached.</summary>
    internal static string SeverityOf(IReadOnlyList<LimitAlarm> alarms, string scope, string field)
    {
        foreach (LimitAlarm alarm in alarms)
        {
            if (string.Equals(alarm.Scope, scope, StringComparison.OrdinalIgnoreCase)
                && string.Equals(alarm.Field, field, StringComparison.OrdinalIgnoreCase))
            {
                return alarm.Severity;
            }
        }

        return FieldLimits.OkSeverity;
    }

    private void ResetSeverities()
    {
        AltitudeSeverity = FieldLimits.OkSeverity;
        VoltageSeverity = FieldLimits.OkSeverity;
        TemperatureSeverity = FieldLimits.OkSeverity;
        ContainerPacketCountSeverity = FieldLimits.OkSeverity;
        GpsLatitudeSeverity = FieldLimits.OkSeverity;
        GpsLongitudeSeverity = FieldLimits.OkSeverity;
        GpsAltitudeSeverity = FieldLimits.OkSeverity;
        GpsSatellitesSeverity = FieldLimits.OkSeverity;

        foreach (string key in _activeLimitAlarmKeys)
            _services.Alarms.Clear(key);
        _activeLimitAlarmKeys.Clear();
    }

    /// <summary>Keeps one card's release chip in sync with the container's R/N flag.</summary>
    private static void ApplyReleased(
        ObservableCollection<PayloadCardViewModel> cards, int index, string flag)
    {
        if (index >= cards.Count)
            return;

        PayloadCardViewModel card = cards[index];
        if (!card.HasReleaseFlag)
            return;

        // Legacy rule: only overwrite on a non-empty flag (keep last known state).
        if (!string.IsNullOrEmpty(flag))
        {
            card.Released = flag;
            card.ReleaseKnown = true;
        }

        card.IsReleased = card.Released == "R";
    }

    private static string F(double value, string format)
        => value.ToString(format, CultureInfo.InvariantCulture);
}

/// <summary>
/// One payload card in the Operate telemetry column: label, packet count, released chip
/// (visible only when the container wire carries the flag) and the payload readings.
/// </summary>
public sealed partial class PayloadCardViewModel : ObservableObject
{
    private double _altitudeValue;
    private double _temperatureValue;
    private bool _hasData;

    public PayloadCardViewModel(string block, string label, bool hasReleaseFlag, UnitSystem units)
    {
        Block = block;
        Label = label;
        HasReleaseFlag = hasReleaseFlag;
        Released = hasReleaseFlag ? "N" : string.Empty;
        ReleaseKnown = false;
        AltitudeUnit = Units.AltitudeUnit(units);
        TemperatureUnit = Units.TemperatureUnit(units);
    }

    /// <summary>Profile block name this card reads; a profile limit scopes to it.</summary>
    public string Block { get; }

    /// <summary>Display name from the profile ("Payload 1" or a custom label).</summary>
    public string Label { get; }

    /// <summary>True when the container wire carries an R/N flag for this payload.</summary>
    public bool HasReleaseFlag { get; }

    [ObservableProperty]
    private string packetCount = "—";

    [ObservableProperty]
    private string altitude = "—";

    [ObservableProperty]
    private string temperature = "—";

    [ObservableProperty]
    private string rotationRate = "—";

    [ObservableProperty]
    private string altitudeUnit = "m";

    [ObservableProperty]
    private string temperatureUnit = "°C";

    [ObservableProperty]
    private string released = "N";

    /// <summary>False until the first frame carries an R/N flag; the chip stays hidden.</summary>
    [ObservableProperty]
    private bool releaseKnown;

    /// <summary>True → green "R" chip, false → red "N" chip.</summary>
    [ObservableProperty]
    private bool isReleased;

    /// <summary>Applies one payload frame and formats it with the active units.</summary>
    public void Apply(PayloadTelemetry payload, UnitSystem units)
    {
        _altitudeValue = payload.Altitude;
        _temperatureValue = payload.Temperature;
        _hasData = true;

        PacketCount = payload.PacketCount.ToString("0000", CultureInfo.InvariantCulture);
        RotationRate = Math.Abs(payload.RotationRate).ToString("0000", CultureInfo.InvariantCulture);
        ApplyUnits(units);
    }

    /// <summary>Re-formats the last payload frame after a unit-system change.</summary>
    public void ApplyUnits(UnitSystem units)
    {
        AltitudeUnit = Units.AltitudeUnit(units);
        TemperatureUnit = Units.TemperatureUnit(units);

        if (!_hasData)
            return;

        Altitude = Units.FormatAltitude(_altitudeValue, units);
        Temperature = Units.FormatTemperature(_temperatureValue, units);
    }

    // ----- limit alarms (see FlightDataViewModel; "ok" keeps the foreground) -----

    [ObservableProperty]
    private string packetCountSeverity = FieldLimits.OkSeverity;

    [ObservableProperty]
    private string altitudeSeverity = FieldLimits.OkSeverity;

    [ObservableProperty]
    private string temperatureSeverity = FieldLimits.OkSeverity;

    [ObservableProperty]
    private string rotationRateSeverity = FieldLimits.OkSeverity;

    /// <summary>Colours this card's readings whose limits the latest frame breached.</summary>
    public void ApplyLimits(IReadOnlyList<LimitAlarm> alarms)
    {
        PacketCountSeverity = FlightDataViewModel.SeverityOf(alarms, Block, "packetCount");
        AltitudeSeverity = FlightDataViewModel.SeverityOf(alarms, Block, "altitude");
        TemperatureSeverity = FlightDataViewModel.SeverityOf(alarms, Block, "temperature");
        RotationRateSeverity = FlightDataViewModel.SeverityOf(alarms, Block, "rotationRate");
    }
}
