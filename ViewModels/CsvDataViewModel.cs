using System.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// CSV Data tab: the imported/loaded CSV rendered as a grid.
///
/// Parity: the Import button mirrors legacy ImportButton_Click (Form1.cs L499-512: dialog
/// titled "Import CSV File", filter "CSV Files (*.csv)|*.csv", then BindData) and the grid
/// mirrors BindData (Form1.cs L601-642: row 0 of the file becomes the columns). Deviations:
/// the import button lives in this tab (legacy kept it in the left rail next to the path
/// box), the rows come from services.SimulationSource — the same import the Simulation
/// panel uses — so a reload also happens on services.SimulationImported (legacy BindData
/// re-read the file itself and did not apply the SendCSV skip rules; rows with '#' or an
/// empty field are dropped here), and ragged rows are padded instead of aborting the whole
/// grid (legacy swallowed the exception and kept the old grid).
/// </summary>
public sealed partial class CsvDataViewModel : ObservableObject
{
    private readonly GcsAppServices _services;

    public CsvDataViewModel(GcsAppServices services)
    {
        _services = services;
        _services.SimulationImported += OnSimulationImported;
        Reload();
    }

    /// <summary>
    /// Auto-generated grid source (legacy dataGridView1.DataSource = dt). Null until a
    /// file is imported — the view then shows the "No CSV imported yet" placeholder.
    /// </summary>
    [ObservableProperty]
    private DataView? data;

    /// <summary>True once a file has been imported (grid visible, even with 0 rows).</summary>
    [ObservableProperty]
    private bool isImported;

    /// <summary>Path of the loaded file (legacy csvTextBox); "—" while nothing is loaded.</summary>
    [ObservableProperty]
    private string csvPath = "—";

    [ObservableProperty]
    private int rowCount;

    /// <summary>Row/skip/error summary shown under the grid; null while nothing happened.</summary>
    [ObservableProperty]
    private string? statusText;

    [RelayCommand]
    private void Import()
    {
        // Legacy ImportButton_Click (Form1.cs L504-505).
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import CSV File",
            Filter = "CSV Files (*.csv)|*.csv",
        };

        if (dialog.ShowDialog() != true)
            return;

        // Raises SimulationImported synchronously → OnSimulationImported → Reload().
        _services.ImportSimulationCsv(dialog.FileName);
        StatusText = _services.SimulationError;
    }

    private void OnSimulationImported(object? sender, EventArgs e)
    {
        // SimulationSource is shared and may be reloaded from either import button.
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            Reload();
        else
            dispatcher.BeginInvoke(Reload);
    }

    /// <summary>Rebuilds the grid from services.SimulationSource. Never throws.</summary>
    private void Reload()
    {
        var source = _services.SimulationSource;

        if (source.ColumnNames.Count == 0)
        {
            // A failed import clears the shared source (CsvTelemetrySource.Load). Legacy
            // BindData kept the previous grid in such a case, so keep ours while an error
            // is pending; otherwise show the empty placeholder.
            if (_services.SimulationError is { } failed && Data is not null)
            {
                StatusText = failed;
                return;
            }

            Data = null;
            IsImported = false;
            RowCount = 0;
            CsvPath = "—";
            StatusText = null;
            return;
        }

        try
        {
            var table = new DataTable();

            // Row 0 of the file becomes the columns (legacy BindData, Form1.cs L615-622).
            for (int i = 0; i < source.ColumnNames.Count; i++)
            {
                string name = source.ColumnNames[i].Trim();
                if (name.Length == 0)
                    name = $"Column{i + 1}";

                // Headerless files repeat row-0 values ("N", "N", ...); DataTable rejects
                // duplicates and legacy BindData then showed nothing at all (it swallowed
                // the exception, Form1.cs L630-641). Keep the grid alive instead.
                string unique = name;
                for (int suffix = 2; table.Columns.Contains(unique); suffix++)
                    unique = $"{name}_{suffix}";

                table.Columns.Add(unique);
            }

            foreach (var row in source.Rows)
            {
                // Pad/truncate: a legacy BindData row with the wrong field count aborted
                // the whole grid; keep ours stable instead (contract: never throw).
                var cells = new object[table.Columns.Count];
                for (int i = 0; i < cells.Length; i++)
                    cells[i] = i < row.Fields.Count ? row.Fields[i] : string.Empty;
                table.Rows.Add(cells);
            }

            Data = table.DefaultView;
            IsImported = true;
            RowCount = table.Rows.Count;
            CsvPath = source.FilePath ?? "—";

            int skipped = source.CommentRowsSkipped + source.IncompleteRowsSkipped;
            StatusText = skipped > 0
                ? $"{RowCount} rows loaded · {skipped} skipped ({source.CommentRowsSkipped} comment, {source.IncompleteRowsSkipped} incomplete)"
                : $"{RowCount} rows loaded";
        }
        catch (Exception ex)
        {
            // Legacy BindData swallowed this silently (Form1.cs L630-641); surface it.
            StatusText = $"Cannot show CSV: {ex.Message}";
        }
    }
}
