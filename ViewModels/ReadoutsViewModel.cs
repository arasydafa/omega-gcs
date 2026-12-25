using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using Gcs.Core.Health;
using Gcs.Core.Models;
using Gcs.Core.Parsing;
using Gcs.Core.Units;
using Gcs.Core.Profile;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>The small value tiles under the altitude: which ones, and what they show.</summary>
public sealed partial class ReadoutsViewModel : ObservableObject, IDisposable
{
    private readonly GcsAppServices _services;
    private TelemetryPacket? _last;
    private readonly AltitudeTrend _trend = new();
    private TelemetryOrigin _trendOrigin;

    [ObservableProperty]
    private TrendShape trendShape = TrendShape.Empty;

    [ObservableProperty]
    private string trendRange = string.Empty;

    public ReadoutsViewModel(GcsAppServices services)
    {
        _services = services;
        _services.FrameAccepted += OnFrame;
        _services.StreamFrameAccepted += OnStreamFrame;
        _services.ProfileChanged += OnShapeChanged;
        _services.UnitsChanged += OnShapeChanged;
        Build();
    }

    public ObservableCollection<ReadoutTileViewModel> Tiles { get; } = new();

    public ObservableCollection<ReadoutChoiceViewModel> Choices { get; } = new();

    private void Build()
    {
        IReadOnlyList<ReadoutDefinition> catalog = Readouts.Catalog(_services.Profile, _services.UnitSystem);
        _services.Settings.Readouts.TryGetValue(_services.Profile.Name, out string[]? saved);
        IReadOnlyList<ReadoutDefinition> chosen = Readouts.Select(catalog, saved);

        Tiles.Clear();
        foreach (ReadoutDefinition definition in chosen)
        {
            var tile = new ReadoutTileViewModel(definition);
            if (_last is { } packet && Readouts.Read(definition, packet, _services.UnitSystem) is { } text)
                tile.Value = text;
            Tiles.Add(tile);
        }

        Choices.Clear();
        foreach (ReadoutDefinition definition in catalog)
        {
            Choices.Add(new ReadoutChoiceViewModel(
                definition, chosen.Any(item => item.Id == definition.Id), Save));
        }
    }

    private void Save()
    {
        var all = new Dictionary<string, string[]>(_services.Settings.Readouts)
        {
            [_services.Profile.Name] = Choices.Where(choice => choice.IsChosen)
                .Select(choice => choice.Id).ToArray(),
        };
        _services.SaveReadouts(all);
        Build();
    }

    private void OnFrame(object? sender, TelemetryPacket packet) => OnUi(() => Apply(packet));

    private void OnStreamFrame(object? sender, TelemetryPacket packet)
    {
        // The primary stream arrives through FrameAccepted.
        if (!packet.IsPrimary)
            OnUi(() => Apply(packet));
    }

    private void Apply(TelemetryPacket packet)
    {
        if (packet.IsPrimary)
        {
            _last = packet;
            Track(packet);
        }

        IReadOnlyList<LimitAlarm> alarms = FieldLimits.Evaluate(_services.Profile.Limits, packet);
        foreach (ReadoutTileViewModel tile in Tiles)
        {
            if (Readouts.Read(tile.Definition, packet, _services.UnitSystem) is not { } text)
                continue;

            tile.Value = text;
            (string scope, string field) = Readouts.LimitTarget(tile.Definition, _services.Profile, packet);
            tile.Severity = FlightDataViewModel.SeverityOf(alarms, scope, field);
        }
    }

    private void Track(TelemetryPacket packet)
    {
        if (!packet.Has(FieldRoles.Altitude))
            return;

        // A replayed curve and a live one must never join.
        if (packet.Origin != _trendOrigin)
        {
            _trend.Clear();
            _trendOrigin = packet.Origin;
        }

        _trend.Add(DateTimeOffset.UtcNow, packet.Container.Altitude);
        TrendShape = _trend.Shape();
        DescribeRange();
    }

    private void DescribeRange()
    {
        UnitSystem units = _services.UnitSystem;
        TrendRange = TrendShape.Segments.Count == 0
            ? string.Empty
            : $"{Gcs.Core.Units.Units.FormatAltitude(TrendShape.Min, units)} to "
              + $"{Gcs.Core.Units.Units.FormatAltitude(TrendShape.Max, units)} {Gcs.Core.Units.Units.AltitudeUnit(units)}";
    }

    private void OnShapeChanged(object? sender, EventArgs e) => OnUi(() =>
    {
        Build();
        DescribeRange();
    });

    private static void OnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            action();
        else
            dispatcher.BeginInvoke(action);
    }

    public void Dispose()
    {
        _services.FrameAccepted -= OnFrame;
        _services.StreamFrameAccepted -= OnStreamFrame;
        _services.ProfileChanged -= OnShapeChanged;
        _services.UnitsChanged -= OnShapeChanged;
    }
}

public sealed partial class ReadoutTileViewModel(ReadoutDefinition definition) : ObservableObject
{
    public ReadoutDefinition Definition { get; } = definition;

    public string Label => Definition.Label;

    public string Unit => Definition.Unit;

    public bool IsPackets => Definition.Id == Readouts.Packets;

    [ObservableProperty]
    private string value = "\u2014";

    [ObservableProperty]
    private string severity = FieldLimits.OkSeverity;
}

public sealed partial class ReadoutChoiceViewModel : ObservableObject
{
    private readonly Action _changed;

    public ReadoutChoiceViewModel(ReadoutDefinition definition, bool chosen, Action changed)
    {
        Id = definition.Id;
        Label = definition.Label;
        isChosen = chosen;
        _changed = changed;
    }

    public string Id { get; }

    public string Label { get; }

    [ObservableProperty]
    private bool isChosen;

    partial void OnIsChosenChanged(bool value) => _changed();
}
