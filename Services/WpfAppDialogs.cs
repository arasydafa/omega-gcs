using Microsoft.Win32;

namespace Omega_Ground_Control_Station.Services;

/// <summary>
/// WPF implementation of <see cref="IAppDialogs"/>: MessageBox and the Win32 file picker.
/// Lives here (not in a view's code-behind) so the views stay dumb.
/// </summary>
public sealed class WpfAppDialogs : IAppDialogs
{
    public bool Confirm(string message, string title)
        => System.Windows.MessageBox.Show(
               message,
               title,
               System.Windows.MessageBoxButton.OKCancel,
               System.Windows.MessageBoxImage.Question,
               // Enter pressed twice must not approve a release or a reset.
               System.Windows.MessageBoxResult.Cancel)
           == System.Windows.MessageBoxResult.OK;

    public string? PickCsvFile(string title = "Import CSV File")
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = "CSV Files (*.csv)|*.csv",
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? PickFolder(string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    public string? SaveFile(string title, string filter, string defaultFileName)
    {
        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = filter,
            FileName = defaultFileName,
            AddExtension = true,
            OverwritePrompt = true,
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
