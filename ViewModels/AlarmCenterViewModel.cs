using System.Collections.ObjectModel;
using System.Globalization;
using System.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gcs.Core.Health;
using Gcs.Logging;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// One station-wide alarm surface: the top banner, the active list, the history and the
/// audible cue. Link health, profile limits and recording health all feed the same
/// registry, so an alarm cannot be visible on one workspace and hidden on another.
/// </summary>
public sealed partial class AlarmCenterViewModel : ObservableObject, IDisposable
{
    private readonly GcsAppServices _services;
    private bool _disposed;

    public AlarmCenterViewModel(GcsAppServices services)
    {
        _services = services;
        _services.Alarms.Changed += OnAlarmChanged;

        Active.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ActiveSummary));
        History.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HistorySummary));

        Rebuild();
    }

    public ObservableCollection<AlarmRow> Active { get; } = new();

    public ObservableCollection<AlarmRow> History { get; } = new();

    [ObservableProperty]
    private bool bannerVisible;

    /// <summary>Highest active alarm, with a count when several are active.</summary>
    [ObservableProperty]
    private string bannerText = string.Empty;

    /// <summary>danger / warn / info for the banner brushes.</summary>
    [ObservableProperty]
    private string bannerSeverity = "warn";

    [ObservableProperty]
    private int activeCount;

    [ObservableProperty]
    private int unacknowledgedCount;

    /// <summary>The full active-alarm count, e.g. "3 active · 2 new".</summary>
    public string ActiveSummary
    {
        get
        {
            if (Active.Count == 0)
                return "No active alarms";

            int unacknowledged = Active.Count(row => !row.Acknowledged);
            return unacknowledged > 0
                ? $"{Active.Count} active · {unacknowledged} new"
                : $"{Active.Count} active · acknowledged";
        }
    }

    public string HistorySummary => History.Count switch
    {
        0 => "No history yet",
        1 => "1 recorded alarm",
        _ => $"{History.Count.ToString(CultureInfo.InvariantCulture)} recorded alarms",
    };

    [ObservableProperty]
    private bool isHistoryOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MuteText))]
    private bool muted;

    public string MuteText => Muted ? "Unmute" : "Mute";

    [RelayCommand]
    private void Acknowledge()
    {
        if (_services.Alarms.ActiveCount == 0)
            return;

        _services.Alarms.AcknowledgeAll();
    }

    [RelayCommand]
    private void ToggleHistory() => IsHistoryOpen = !IsHistoryOpen;

    [RelayCommand]
    private void ToggleMute() => Muted = !Muted;

    private void OnAlarmChanged(object? sender, AlarmChange change)
    {
        Dispatcher? dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            Handle(change);
        else
            dispatcher.BeginInvoke(() => Handle(change));
    }

    private void Handle(AlarmChange change)
    {
        if (_disposed)
            return;

        Log(change);
        Rebuild();

        if (!Muted
            && change.Kind is AlarmChangeKind.Raised or AlarmChangeKind.Updated
            && !change.Alarm.Acknowledged)
        {
            PlayCue(change.Alarm.Severity);
        }
    }

    private void Rebuild()
    {
        IReadOnlyList<Alarm> active = _services.Alarms.Active;
        IReadOnlyList<Alarm> history = _services.Alarms.History;

        Active.Clear();
        foreach (Alarm alarm in active)
            Active.Add(new AlarmRow(alarm));

        History.Clear();
        foreach (Alarm alarm in history)
            History.Add(new AlarmRow(alarm));

        ActiveCount = active.Count;
        UnacknowledgedCount = _services.Alarms.UnacknowledgedCount;
        BannerVisible = active.Count > 0;

        if (active.Count == 0)
        {
            BannerText = string.Empty;
            BannerSeverity = "warn";
            return;
        }

        Alarm top = active[0];
        string prefix = active.Count > 1
            ? $"{active.Count} ACTIVE — "
            : string.Empty;

        BannerText = $"{prefix}{top.Title} — {top.Message}";
        BannerSeverity = top.Severity switch
        {
            AlarmSeverity.Danger => "danger",
            AlarmSeverity.Warning => "warn",
            _ => "info",
        };
    }

    private void Log(AlarmChange change)
    {
        Alarm alarm = change.Alarm;
        FlightEventSeverity severity = alarm.Severity switch
        {
            AlarmSeverity.Danger => FlightEventSeverity.Danger,
            AlarmSeverity.Warning => FlightEventSeverity.Warning,
            _ => FlightEventSeverity.Info,
        };

        string message = change.Kind switch
        {
            AlarmChangeKind.Raised => $"Alarm raised: {alarm.Title}",
            AlarmChangeKind.Updated => $"Alarm updated: {alarm.Title}",
            AlarmChangeKind.Acknowledged => $"Alarm acknowledged: {alarm.Title}",
            AlarmChangeKind.Cleared => $"Alarm cleared: {alarm.Title}",
            _ => $"Alarm: {alarm.Title}",
        };

        _services.EventLog.Write(
            FlightEventKind.Alarm,
            change.Kind == AlarmChangeKind.Cleared ? FlightEventSeverity.Info : severity,
            message,
            alarm.Message,
            "alarm");
    }

    private static void PlayCue(AlarmSeverity severity)
    {
        try
        {
            if (severity == AlarmSeverity.Danger)
                SystemSounds.Hand.Play();
            else if (severity == AlarmSeverity.Warning)
                SystemSounds.Exclamation.Play();
        }
        catch
        {
            // A muted or audio-less station still has the visual alarm.
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _services.Alarms.Changed -= OnAlarmChanged;
    }
}

/// <summary>Display projection of one <see cref="Alarm"/>.</summary>
public sealed record AlarmRow(Alarm Alarm)
{
    public string Key => Alarm.Key;

    public string AtText => Alarm.RaisedAt.ToLocalTime()
        .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public string TimeText => Alarm.RaisedAt.ToLocalTime()
        .ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    public string Title => Alarm.Title;

    public string Message => Alarm.Message;

    public bool Acknowledged => Alarm.Acknowledged;

    public bool IsActive => Alarm.ClearedAt is null;

    public bool IsCleared => Alarm.ClearedAt is not null;

    public string Severity => Alarm.Severity switch
    {
        AlarmSeverity.Danger => "danger",
        AlarmSeverity.Warning => "warn",
        _ => "info",
    };

    public string SeverityText => Alarm.Severity.ToString().ToUpperInvariant();

    public string StateText => IsCleared ? "CLEARED" : Acknowledged ? "ACKNOWLEDGED" : "ACTIVE";
}
