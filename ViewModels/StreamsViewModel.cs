using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Gcs.Core.Models;
using Gcs.Core.Parsing;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>One named value on a stream card.</summary>
public sealed partial class StreamRow : ObservableObject
{
    public StreamRow(string name, string unit) => (Name, Unit) = (name, unit);

    public string Name { get; }

    public string Unit { get; }

    [ObservableProperty]
    private string value = "—";
}

/// <summary>The latest frame of one stream.</summary>
public sealed partial class StreamCard : ObservableObject
{
    public StreamCard(StreamDefinition definition, bool isPrimary)
    {
        Name = definition.Name;
        Role = isPrimary ? "PRIMARY" : "SECONDARY";
        Rows = definition.Fields
            .OrderBy(column => column.Index)
            .Select(column => new StreamRow(column.Name, column.Unit))
            .ToList();
    }

    public string Name { get; }

    public string Role { get; }

    public IReadOnlyList<StreamRow> Rows { get; }

    public long Frames { get; private set; }

    public DateTimeOffset? LastAt { get; private set; }

    [ObservableProperty]
    private string status = "No frames yet";

    public void Apply(TelemetryPacket packet)
    {
        for (int i = 0; i < Rows.Count && i < packet.Values.Count; i++)
        {
            string text = packet.Values[i].Text;
            Rows[i].Value = text.Length > 0 ? text : "—";
        }

        Frames++;
        LastAt = packet.ReceivedAt;
        Refresh(DateTimeOffset.UtcNow);
    }

    public void Refresh(DateTimeOffset now)
    {
        if (LastAt is { } at)
            Status = $"{Frames} frames · {Math.Max(0, (int)(now - at).TotalSeconds)} s ago";
    }
}

/// <summary>
/// Every stream of the active profile side by side, so a second source is visible even
/// though the main readouts follow only the first one.
/// </summary>
public sealed partial class StreamsViewModel : ObservableObject, IDisposable
{
    private readonly GcsAppServices _services;
    private readonly DispatcherTimer _age;

    public StreamsViewModel(GcsAppServices services)
    {
        _services = services;
        _services.StreamFrameAccepted += OnFrame;
        _services.ProfileChanged += OnProfileChanged;
        _age = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _age.Tick += (_, _) =>
        {
            foreach (StreamCard card in Streams)
                card.Refresh(DateTimeOffset.UtcNow);
        };
        _age.Start();
        Rebuild();
    }

    public ObservableCollection<StreamCard> Streams { get; } = new();

    public bool HasStreams => Streams.Count > 0;

    public void Apply(TelemetryPacket packet)
        => Streams.FirstOrDefault(card => card.Name == packet.Stream)?.Apply(packet);

    public void Dispose()
    {
        _age.Stop();
        _services.StreamFrameAccepted -= OnFrame;
        _services.ProfileChanged -= OnProfileChanged;
    }

    private void OnFrame(object? sender, TelemetryPacket packet)
        => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => Apply(packet));

    private void OnProfileChanged(object? sender, EventArgs e) => Rebuild();

    private void Rebuild()
    {
        Streams.Clear();
        IReadOnlyList<StreamDefinition> definitions = _services.Profile.Streams;

        for (int i = 0; i < definitions.Count; i++)
            Streams.Add(new StreamCard(definitions[i], isPrimary: i == 0));

        OnPropertyChanged(nameof(HasStreams));
    }
}
