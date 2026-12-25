namespace Omega_Ground_Control_Station.Services;

/// <summary>
/// Small abstraction over modal UI so view models stay free of MessageBox / dialogs.
/// Implemented by <see cref="WpfAppDialogs"/> (the WPF project itself owns the implementation).
/// </summary>
public interface IAppDialogs
{
    /// <summary>OK/Cancel confirmation (Power and Restart buttons). True = user confirmed.</summary>
    bool Confirm(string message, string title);

    /// <summary>Folder picker, for example a USB drive. Null when cancelled.</summary>
    string? PickFolder(string title);

    /// <summary>CSV file picker. Null when cancelled. Legacy title "Import CSV File".</summary>
    string? PickCsvFile(string title = "Import CSV File");

    /// <summary>Save-file picker. Null when cancelled; the default name is only a suggestion.</summary>
    string? SaveFile(string title, string filter, string defaultFileName);
}
