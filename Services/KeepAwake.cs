using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Omega_Ground_Control_Station.Services;

/// <summary>
/// Stops Windows from sleeping or blanking the screen while the station is listening.
/// A power request belongs to the process, so it may be set from any thread, and
/// Windows drops it if the process dies.
/// </summary>
internal sealed class KeepAwake : IDisposable
{
    private readonly object _gate = new();
    private SafeFileHandle? _request;
    private bool _disposed;

    public bool IsActive { get; private set; }

    public void Set(bool active)
    {
        lock (_gate)
        {
            if (_disposed || active == IsActive)
                return;

            if (_request is null)
            {
                var context = new ReasonContext
                {
                    Version = 0,
                    Flags = 1, // POWER_REQUEST_CONTEXT_SIMPLE_STRING
                    Reason = "Receiving telemetry",
                };
                _request = PowerCreateRequest(ref context);
            }

            if (_request.IsInvalid)
                return;

            bool system = active
                ? PowerSetRequest(_request, PowerRequest.SystemRequired)
                : PowerClearRequest(_request, PowerRequest.SystemRequired);
            bool display = active
                ? PowerSetRequest(_request, PowerRequest.DisplayRequired)
                : PowerClearRequest(_request, PowerRequest.DisplayRequired);

            if (system && display)
                IsActive = active;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            Set(false);
            _disposed = true;
            _request?.Dispose();
        }
    }

    private enum PowerRequest
    {
        DisplayRequired = 0,
        SystemRequired = 1,
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ReasonContext
    {
        public uint Version;
        public uint Flags;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string Reason;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle PowerCreateRequest(ref ReasonContext context);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerSetRequest(SafeFileHandle request, PowerRequest type);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerClearRequest(SafeFileHandle request, PowerRequest type);
}
