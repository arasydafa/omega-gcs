using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Data;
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
    private bool _bulkLoading;
    private bool _disposed;

    public EventsViewModel(GcsAppServices services)
    {
        _services = services;
        _services.EventLog.Written += OnEventWritten;

        EventsView = CollectionViewSource.GetDefaultView(Events);
        EventsView.Filter = FilterEvent;

        Events.CollectionChanged += (_, _) =>
        {
            if (_bulkLoading)
                return;

            OnPropertyChanged(nameof(HasEvents));
            OnPropertyChanged(nameof(EventsSummary));
            OnPropertyChanged(nameof(HasVisibleEvents));
            OnPropertyChanged(nameof(EmptyEventsText));
        };

        Refresh();
    }

    public ObservableCollection<FlightEventRow> Events { get; } = new();

    /// <summary>The filtered view bound by the timeline.</summary>
    public ICollectionView EventsView { get; }

    public string EventsDirectory => _services.EventLog.DirectoryPath;

    public bool HasEvents => Events.Count > 0;

    public bool HasSelection => SelectedEvent is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EventsSummary))]
    [NotifyPropertyChangedFor(nameof(EmptyEventsText))]
    [NotifyPropertyChangedFor(nameof(HasVisibleEvents))]
    private string searchText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EventsSummary))]
    [NotifyPropertyChangedFor(nameof(EmptyEventsText))]
    [NotifyPropertyChangedFor(nameof(HasVisibleEvents))]
    private bool onlyAlerts;

    public bool HasVisibleEvents => EventsView is not null && EventsView.Cast<object>().Any();

    public string EmptyEventsText => !HasEvents
        ? "No events yet. Link transitions, commands and alarms will appear here."
        : "No events match this filter.";

    public string EventsSummary
    {
        get
        {
            int total = Events.Count;
            int visible = EventsView is null ? total : EventsView.Cast<object>().Count();

            if (!string.IsNullOrWhiteSpace(SearchText) || OnlyAlerts)
                return $"{visible} of {total} events";

            return total switch
            {
                0 => "No events yet",
                1 => "1 event",
                _ => $"{total.ToString(CultureInfo.InvariantCulture)} events (newest first)",
            };
        }
    }

    partial void OnSearchTextChanged(string value) => RefreshView();

    partial void OnOnlyAlertsChanged(bool value) => RefreshView();

    private bool FilterEvent(object item)
    {
        if (item is not FlightEventRow row)
            return false;

        if (OnlyAlerts && row.Severity == "info")
            return false;

        string query = (SearchText ?? string.Empty).Trim();
        if (query.Length == 0)
            return true;

        return row.Message.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.KindText.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.Source.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (row.Detail?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private void RefreshView()
    {
        EventsView.Refresh();

        if (SelectedEvent is not null && !EventsView.Contains(SelectedEvent))
            SelectedEvent = EventsView.Cast<FlightEventRow>().FirstOrDefault();

        OnPropertyChanged(nameof(EventsSummary));
        OnPropertyChanged(nameof(HasVisibleEvents));
        OnPropertyChanged(nameof(EmptyEventsText));
    }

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

        _bulkLoading = true;
        try
        {
            Events.Clear();
            for (int i = entries.Count - 1; i >= 0; i--)
                Events.Add(new FlightEventRow(entries[i]));
        }
        finally
        {
            _bulkLoading = false;
        }

        EventsView.Refresh();

        SelectedEvent = EventsView.Cast<FlightEventRow>().FirstOrDefault(e =>
                e.AtText == selectedAt && e.Message == selectedMessage)
            ?? EventsView.Cast<FlightEventRow>().FirstOrDefault();

        Error = null;
        OnPropertyChanged(nameof(HasEvents));
        OnPropertyChanged(nameof(EventsSummary));
        OnPropertyChanged(nameof(HasVisibleEvents));
        OnPropertyChanged(nameof(EmptyEventsText));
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

        if (SelectedEvent is not null && !Events.Contains(SelectedEvent))
            SelectedEvent = EventsView.Cast<FlightEventRow>().FirstOrDefault();

        if (SelectedEvent is null && FilterEvent(row))
            SelectedEvent = row;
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
