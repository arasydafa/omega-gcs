using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gcs.Logging;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// Station event timeline (Analyze workspace): link transitions, commands, mode/state
/// changes, alarms and session boundaries. It shows the current daily station log and
/// follows new events live; the same events are mirrored into a session folder while a
/// flight session is active.
/// </summary>
public sealed partial class EventsViewModel : ObservableObject, IDisposable
{
    private const int VisibleLimit = 2000;
    private const int LoadLimit = 1000;

    private readonly GcsAppServices _services;
    private bool _disposed;

    public EventsViewModel(GcsAppServices services)
    {
        _services = services;
        _services.EventLog.Written += OnEventWritten;

        Events.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasEvents));
            OnPropertyChanged(nameof(EventsSummary));
        };

        Refresh();
    }

    public ObservableCollection<FlightEventRow> Events { get; } = new();

    public string EventsDirectory => _services.EventLog.DirectoryPath;

    public bool HasEvents => Events.Count > 0;

    public bool HasSelection => SelectedEvent is not null;

    public string EventsSummary => Events.Count switch
    {
        0 => "No events yet",
        1 => "1 event",
        _ => $"{Events.Count.ToString(CultureInfo.InvariantCulture)} events (newest first)",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private FlightEventRow? selectedEvent;

    [ObservableProperty]
    private string? error;

    /// <summary>Re-reads the current daily station log, newest first.</summary>
    [RelayCommand]
    private void Refresh()
    {
        string? selectedAt = SelectedEvent?.AtText;
        string? selectedMessage = SelectedEvent?.Message;

        IReadOnlyList<FlightEvent> entries =
            FlightEventRecorder.ReadLatestStation(EventsDirectory, LoadLimit);

        Events.Clear();
        for (int i = entries.Count - 1; i >= 0; i--)
            Events.Add(new FlightEventRow(entries[i]));

        SelectedEvent = Events.FirstOrDefault(e =>
            e.AtText == selectedAt && e.Message == selectedMessage);
        SelectedEvent ??= Events.FirstOrDefault();

        Error = null;
        OnPropertyChanged(nameof(HasEvents));
        OnPropertyChanged(nameof(EventsSummary));
    }

    [RelayCommand]
    private void OpenEventsFolder()
    {
        try
        {
            Directory.CreateDirectory(EventsDirectory);
            Process.Start(new ProcessStartInfo(EventsDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Error = $"Could not open {EventsDirectory}: {ex.Message}";
        }
    }

    private void OnEventWritten(object? sender, FlightEvent entry)
    {
        Dispatcher? dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            Add(entry);
        else
            dispatcher.BeginInvoke(() => Add(entry));
    }

    private void Add(FlightEvent entry)
    {
        if (_disposed)
            return;

        var row = new FlightEventRow(entry);
        Events.Insert(0, row);

        while (Events.Count > VisibleLimit)
            Events.RemoveAt(Events.Count - 1);

        SelectedEvent ??= row;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _services.EventLog.Written -= OnEventWritten;
    }
}

/// <summary>Display projection of one <see cref="FlightEvent"/>.</summary>
public sealed record FlightEventRow(FlightEvent Entry)
{
    public string AtText => Entry.At.ToLocalTime()
        .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public string TimeText => Entry.At.ToLocalTime()
        .ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    public string KindText => Entry.Kind.ToString().ToUpperInvariant();

    public string Severity => Entry.Severity switch
    {
        FlightEventSeverity.Danger => "danger",
        FlightEventSeverity.Warning => "warn",
        _ => "info",
    };

    public string SeverityText => Entry.Severity.ToString().ToUpperInvariant();

    public string Source => Entry.Source;

    public string Message => Entry.Message;

    public string? Detail => Entry.Detail;

    public bool HasDetail => !string.IsNullOrWhiteSpace(Entry.Detail);
}
