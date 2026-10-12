namespace Omega_Ground_Control_Station.Services;

/// <summary>
/// Small abstraction over modal UI so view models stay free of MessageBox / dialogs.
/// Implemented by <see cref="WpfAppDialogs"/> (the WPF project itself owns the implementation).
/// </summary>
public interface IAppDialogs
{
    /// <summary>OK/Cancel confirmation (Power and Restart buttons). True = user confirmed.</summary>
    bool Confirm(string message, string title);

    /// <summary>CSV file picker. Null when cancelled. Legacy title "Import CSV File".</summary>
    string? PickCsvFile(string title = "Import CSV File");
}
