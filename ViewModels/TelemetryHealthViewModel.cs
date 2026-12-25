using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Gcs.Core.Health;
using Gcs.Core.Models;
using Gcs.Core.Parsing;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// Station-wide telemetry health: the top-bar pill, the alert banner and the stale
/// dimming on the Operate readouts all bind to this one object. It samples the pure
/// <see cref="TelemetryHealthTracker"/> once per second so a link that goes quiet is
/// visible even when no frame, command or window event arrives.
/// </summary>
public sealed partial class TelemetryHealthViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan LostAfter = TimeSpan.FromSeconds(10);

    private readonly GcsAppServices _services;
    private readonly TelemetryHealthTracker _tracker = new(StaleAfter, LostAfter);
    private readonly DispatcherTimer _timer;
    private DateTimeOffset? _rateSampledAt;
    private int _rateAcceptedFrames;
    private bool _disposed;

    public TelemetryHealthViewModel(GcsAppServices services)
    {
        _services = services;
        services.FrameAccepted += OnFrameAccepted;
        services.FrameRejected += OnFrameRejected;
        services.SerialFaulted += OnSerialFaulted;

        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _timer.Tick += OnTimerTick;
        _timer.Start();

        Refresh();
    }

    /// <summary>"NO DATA" / "LIVE 0.4 s" / "STALE 5 s" / "LOST 12 s".</summary>
    [ObservableProperty]
    private string lossText = "—";

    [ObservableProperty]
    private string pillText = "NO DATA";

    /// <summary>neutral / success / warn / danger — the view maps it to a brush.</summary>
    [ObservableProperty]
    private string pillSeverity = "neutral";

    /// <summary>Long-form tooltip: frame counts, age and the last parse rejection.</summary>
    [ObservableProperty]
    private string detailText = "No telemetry frames received yet.";

    /// <summary>True while the link is fresh; other view models dim stale readouts.</summary>
    [ObservableProperty]
    private bool isLive;

    [ObservableProperty]
    private bool isStale;

    [ObservableProperty]
    private bool isLost;

    [ObservableProperty]
    private bool hasTelemetry;

    [ObservableProperty]
    private int acceptedFrames;

    [ObservableProperty]
    private int rejectedFrames;

    /// <summary>Accepted frames per second over the last sampling window.</summary>
    [ObservableProperty]
    private string packetRateText = "—";

    /// <summary>Re-samples the clock so a silent link crosses Stale/Lost without new input.</summary>
    private void OnTimerTick(object? sender, EventArgs e) => Refresh();

    private void OnFrameAccepted(object? sender, TelemetryPacket packet)
        => OnUi(() =>
        {
            // The tracker itself ignores replay origins; history never makes the link
            // healthy and never clears a real fault.
            _tracker.FrameAccepted(DateTime.UtcNow, packet.Origin);
            Refresh();
        });

    private void OnFrameRejected(object? sender, ParseResult result)
    {
        string reason = result.Message ?? result.Error.ToString();
        OnUi(() =>
        {
            _tracker.FrameRejected(reason);
            Refresh();
        });
    }

    private void OnSerialFaulted(object? sender, string message)
        => OnUi(() =>
        {
            _tracker.LinkFaulted(message);
            Refresh();
        });

    private void Refresh()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        TelemetryHealthSnapshot snapshot = _tracker.Snapshot(now.UtcDateTime);
        PacketSequenceSnapshot sequence = _services.Sequence.Snapshot;
        string age = FormatAge(snapshot.Age);
        UpdatePacketRate(snapshot.AcceptedFrames, now);

        IsLive = snapshot.State == TelemetryHealthState.Live;
        IsStale = snapshot.State == TelemetryHealthState.Stale;
        IsLost = snapshot.State == TelemetryHealthState.Lost;
        HasTelemetry = snapshot.AcceptedFrames > 0;
        AcceptedFrames = snapshot.AcceptedFrames;
        RejectedFrames = snapshot.RejectedFrames;

        PillText = snapshot.State switch
        {
            TelemetryHealthState.Live => $"LIVE {age}",
            TelemetryHealthState.Stale => $"STALE {age}",
            TelemetryHealthState.Lost => $"LOST {age}",
            _ => "NO DATA",
        };

        PillSeverity = snapshot.State switch
        {
            TelemetryHealthState.Live => "success",
            TelemetryHealthState.Stale => "warn",
            TelemetryHealthState.Lost => "danger",
            _ => "neutral",
        };

        DetailText = BuildDetail(snapshot, age, sequence);
        LossText = DescribeLoss(sequence, now);

        // Link health is one alarm family. The registry dedupes repeated polls and the
        // alarm center decides how the banner/audio/history present it.
        if (snapshot.LinkFaulted)
        {
            Raise(
                "telemetry.fault",
                AlarmSeverity.Danger,
                "TELEMETRY LINK LOST",
                $"{snapshot.LinkFaultMessage}. Values on screen may be stale.");
            Clear("telemetry.lost", "telemetry.stale", "telemetry.rejected", "telemetry.gap");
            ClearLimitAlarms();
        }
        else if (snapshot.State == TelemetryHealthState.Lost)
        {
            Raise(
                "telemetry.lost",
                AlarmSeverity.Danger,
                "TELEMETRY LOST",
                "No frame for more than 10 s. Values on screen are stale.");
            Clear("telemetry.fault", "telemetry.stale", "telemetry.gap");
            RaiseRejects(snapshot);
            ClearLimitAlarms();
        }
        else if (snapshot.State == TelemetryHealthState.Stale)
        {
            Raise(
                "telemetry.stale",
                AlarmSeverity.Warning,
                "TELEMETRY STALE",
                "No frame for more than 3 s. Values on screen may be outdated.");
            Clear("telemetry.fault", "telemetry.lost", "telemetry.gap");
            RaiseRejects(snapshot);
        }
        else
        {
            Clear("telemetry.fault", "telemetry.lost", "telemetry.stale");
            RaiseRejects(snapshot);
            UpdateGapAlarm(sequence, now);
        }
    }

    /// <summary>A recent forward jump in the firmware packet counter means frames were lost.</summary>
    private void UpdateGapAlarm(PacketSequenceSnapshot sequence, DateTimeOffset now)
    {
        if (sequence.LastGapAt is { } gapAt
            && now - gapAt <= TimeSpan.FromSeconds(15))
        {
            Raise(
                "telemetry.gap",
                AlarmSeverity.Warning,
                "TELEMETRY GAP",
                $"{sequence.LastGapMissingFrames} frame(s) missing; the link dropped packets.");
        }
        else
        {
            Clear("telemetry.gap");
        }
    }

    private void RaiseRejects(TelemetryHealthSnapshot snapshot)
    {
        if (snapshot.RejectsSinceAccept > 0)
        {
            Raise(
                "telemetry.rejected",
                AlarmSeverity.Danger,
                "FRAME REJECTED",
                $"Last reason: {snapshot.LastRejectReason}. Showing the last accepted values.");
        }
        else
        {
            Clear("telemetry.rejected");
        }
    }

    private void Raise(string key, AlarmSeverity severity, string title, string message)
        => _services.Alarms.Raise(key, severity, title, message);

    private void Clear(params string[] keys)
    {
        foreach (string key in keys)
            _services.Alarms.Clear(key);
    }

    /// <summary>Without a live reading the last breached limit is no longer current.</summary>
    private void ClearLimitAlarms() => _services.Alarms.ClearByPrefix("limit.");

    private void UpdatePacketRate(int acceptedFrames, DateTimeOffset now)
    {
        if (_rateSampledAt is null)
        {
            _rateSampledAt = now;
            _rateAcceptedFrames = acceptedFrames;
            return;
        }

        double seconds = (now - _rateSampledAt.Value).TotalSeconds;
        if (seconds < 1)
            return;

        int delta = Math.Max(0, acceptedFrames - _rateAcceptedFrames);
        PacketRateText = (delta / seconds).ToString("0.0", CultureInfo.InvariantCulture) + "/s";
        _rateSampledAt = now;
        _rateAcceptedFrames = acceptedFrames;
    }

    private string BuildDetail(
        TelemetryHealthSnapshot snapshot,
        string age,
        PacketSequenceSnapshot sequence)
    {
        if (snapshot.AcceptedFrames == 0)
        {
            string suffix = snapshot.RejectedFrames > 0
                ? $" {snapshot.RejectedFrames} frame(s) rejected."
                : string.Empty;
            return $"No telemetry frames received yet.{suffix}";
        }

        string rejects = snapshot.RejectedFrames > 0
            ? $" | {snapshot.RejectedFrames} rejected"
            : string.Empty;
        string rate = PacketRateText == "-" ? string.Empty : $" | {PacketRateText}";
        string gaps = sequence.TotalMissingFrames > 0
            ? $" | {sequence.TotalMissingFrames} missing"
            : string.Empty;
        string resets = sequence.Resets > 0
            ? $" | {sequence.Resets} counter reset(s)"
            : string.Empty;
        return $"Last frame {age} ago | {snapshot.AcceptedFrames} accepted{rejects}{rate}{gaps}{resets}.";
    }
    /// <summary>Loss over the last minute; a dash when the profile has no packet counter.</summary>
    private string DescribeLoss(PacketSequenceSnapshot sequence, DateTimeOffset now)
    {
        if (sequence.LastPacketCount is null)
            return "—";

        (int received, int missing) = _services.Sequence.Recent(now, TimeSpan.FromSeconds(60));
        return received + missing == 0
            ? "—"
            : (100.0 * missing / (received + missing)).ToString("0.#", CultureInfo.InvariantCulture) + " %";
    }

    private static string FormatAge(TimeSpan? age)
    {
        if (age is null)
            return "—";

        double seconds = age.Value.TotalSeconds;
        return seconds < 10
            ? seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s"
            : Math.Round(seconds).ToString("0", CultureInfo.InvariantCulture) + " s";
    }

    private void OnUi(Action action)
    {
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        dispatcher.BeginInvoke(action);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTimerTick;
        _services.FrameAccepted -= OnFrameAccepted;
        _services.FrameRejected -= OnFrameRejected;
        _services.SerialFaulted -= OnSerialFaulted;
        GC.SuppressFinalize(this);
    }
}
