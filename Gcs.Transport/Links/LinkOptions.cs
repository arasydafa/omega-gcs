namespace Gcs.Transport.Links;

/// <summary>
/// Which physical link the station talks over (persisted in appsettings.json).
/// The default is serial so a fresh install behaves exactly like the legacy GUI;
/// TCP and UDP put their endpoints here instead of in the serial options.
/// </summary>
public sealed record LinkOptions
{
    public const string SerialKind = "serial";
    public const string TcpKind = "tcp";
    public const string UdpKind = "udp";

    /// <summary>Active link kind: "serial" (default), "tcp" or "udp".</summary>
    public string Kind { get; init; } = SerialKind;

    /// <summary>TCP downlink/uplink host (kind "tcp").</summary>
    public string TcpHost { get; init; } = "127.0.0.1";

    /// <summary>TCP port (kind "tcp").</summary>
    public int TcpPort { get; init; } = 5000;

    /// <summary>Local UDP port to bind; 0 lets the OS pick one (kind "udp").</summary>
    public int UdpListenPort { get; init; }

    /// <summary>Optional UDP uplink target host; empty means receive-only.</summary>
    public string UdpRemoteHost { get; init; } = string.Empty;

    /// <summary>UDP uplink target port; 0 means no uplink.</summary>
    public int UdpRemotePort { get; init; }

    /// <summary>When set, datagrams from any other IP address are ignored (kind "udp").</summary>
    public string UdpAllowedSender { get; init; } = string.Empty;

    /// <summary>True when the station rides a serial port (legacy default).</summary>
    public bool IsSerial
        => Kind.Equals(SerialKind, StringComparison.OrdinalIgnoreCase);

    /// <summary>Clamps values the UI may have left in a bad state; never throws.</summary>
    public LinkOptions Normalized()
    {
        var kind = Kind.Trim().ToLowerInvariant() switch
        {
            TcpKind => TcpKind,
            UdpKind => UdpKind,
            _ => SerialKind, // Unknown kinds fall back to the legacy link.
        };

        return this with
        {
            Kind = kind,
            TcpHost = string.IsNullOrWhiteSpace(TcpHost) ? "127.0.0.1" : TcpHost.Trim(),
            TcpPort = TcpPort is > 0 and <= 65535 ? TcpPort : 5000,
            UdpListenPort = UdpListenPort is >= 0 and <= 65535 ? UdpListenPort : 0,
            UdpRemoteHost = UdpRemoteHost.Trim(),
            UdpAllowedSender = (UdpAllowedSender ?? string.Empty).Trim(),
            UdpRemotePort = UdpRemotePort is > 0 and <= 65535 ? UdpRemotePort : 0,
        };
    }
}
