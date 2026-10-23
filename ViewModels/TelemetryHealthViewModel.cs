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
    private string pillText = "NO DATA";

    /// <summary>neutral / success / warn / danger — the view maps it to a brush.</summary>
    [ObservableProperty]
    private string pillSeverity = "neutral";

    /// <summary>Long-form tooltip: frame counts, age and the last parse rejection.</summary>
    [ObservableProperty]
    private string detailText = "No telemetry frames received yet.";

    [ObservableProperty]
    private bool bannerVisible;

    [ObservableProperty]
    private string bannerText = string.Empty;

    /// <summary>warn / danger; info is reserved for future notices.</summary>
    [ObservableProperty]
    private string bannerSeverity = "warn";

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
        TelemetryHealthSnapshot snapshot = _tracker.Snapshot(DateTime.UtcNow);
        string age = FormatAge(snapshot.Age);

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

        DetailText = BuildDetail(snapshot, age);

        if (snapshot.LinkFaulted)
        {
            ShowBanner($"TELEMETRY LINK LOST — {snapshot.LinkFaultMessage}. " +
                       "Values on screen may be stale.", "danger");
        }
        else if (snapshot.RejectsSinceAccept > 0)
        {
            ShowBanner($"FRAME REJECTED ×{snapshot.RejectsSinceAccept} — {snapshot.LastRejectReason}. " +
                       "Showing the last accepted values.", "danger");
        }
        else if (snapshot.State == TelemetryHealthState.Lost)
        {
            ShowBanner($"TELEMETRY LOST — no frame for {age}. " +
                       "Values on screen are stale.", "danger");
        }
        else if (snapshot.State == TelemetryHealthState.Stale)
        {
            ShowBanner($"TELEMETRY STALE — no frame for {age}. " +
                       "Values on screen may be outdated.", "warn");
        }
        else
        {
            BannerVisible = false;
        }
    }

    private string BuildDetail(TelemetryHealthSnapshot snapshot, string age)
    {
        if (snapshot.AcceptedFrames == 0)
        {
            string suffix = snapshot.RejectedFrames > 0
                ? $" {snapshot.RejectedFrames} frame(s) rejected."
                : string.Empty;
            return $"No telemetry frames received yet.{suffix}";
        }

        string rejects = snapshot.RejectedFrames > 0
            ? $" · {snapshot.RejectedFrames} rejected"
            : string.Empty;
        return $"Last frame {age} ago · {snapshot.AcceptedFrames} accepted{rejects}.";
    }

    private void ShowBanner(string text, string severity)
    {
        BannerText = text;
        BannerSeverity = severity;
        BannerVisible = true;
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
