using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Gcs.Core.Models;
using Gcs.Core.Profile;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// One extra CSV-grid column for a profile-declared custom field: the header text
/// (the field's display label) and the row binding path. Rows expose their custom
/// cells as a list in wire order, so a column binds "CustomCells[i]" — no converter,
/// no code-behind.
/// </summary>
public sealed record CsvColumnSpec(string Header, string Path, double MinWidth = 108)
{
    /// <summary>
    /// Column specs for a scope's custom field bindings, in wire order — the same
    /// order the parser fills <c>CustomCells</c> with.
    /// </summary>
    public static IReadOnlyList<CsvColumnSpec> ForCustomFields(
        IReadOnlyList<FieldBinding> customFields,
        double minWidth = 108)
    {
        var specs = new List<CsvColumnSpec>(customFields.Count);

        for (int i = 0; i < customFields.Count; i++)
            specs.Add(new CsvColumnSpec(
                customFields[i].DisplayLabel(), $"CustomCells[{i}]", minWidth));

        return specs;
    }
}

/// <summary>
/// Formats the custom field values of one frame into grid cells: numbers with the
/// invariant culture (same as the CSV logger), text verbatim with "—" as the empty
/// placeholder — the convention every other cell of the CSV grids follows.
/// </summary>
public static class CustomCellText
{
    private const string Placeholder = "—";

    public static IReadOnlyList<string> From(IReadOnlyList<CustomFieldValue> fields)
    {
        if (fields.Count == 0)
            return Array.Empty<string>();

        var cells = new string[fields.Count];

        for (int i = 0; i < fields.Count; i++)
        {
            CustomFieldValue field = fields[i];

            if (!field.IsNumeric)
            {
                cells[i] = string.IsNullOrWhiteSpace(field.Text) ? Placeholder : field.Text;
            }
            else
            {
                cells[i] = field.Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        return cells;
    }
}

/// <summary>
/// Attached property that materializes the custom-field columns of a CSV grid from a
/// VM-provided spec list (the legacy columns stay declared in XAML; custom columns are
/// appended after them, mirroring the file layout). Re-evaluating the list rebuilds
/// only the columns this property owns.
/// </summary>
public static class CsvGridColumns
{
    public static readonly DependencyProperty ColumnsProperty =
        DependencyProperty.RegisterAttached(
            "Columns",
            typeof(IReadOnlyList<CsvColumnSpec>),
            typeof(CsvGridColumns),
            new PropertyMetadata(null, OnColumnsChanged));

    public static IReadOnlyList<CsvColumnSpec>? GetColumns(DependencyObject d)
        => (IReadOnlyList<CsvColumnSpec>?)d.GetValue(ColumnsProperty);

    public static void SetColumns(DependencyObject d, IReadOnlyList<CsvColumnSpec>? value)
        => d.SetValue(ColumnsProperty, value);

    private static void OnColumnsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid)
            return;

        // Drop columns materialized by a previous spec list, leaving the XAML-declared
        // legacy columns untouched.
        for (int i = grid.Columns.Count - 1; i >= 0; i--)
        {
            if (IsGenerated(grid.Columns[i]))
                grid.Columns.RemoveAt(i);
        }

        if (e.NewValue is not IReadOnlyList<CsvColumnSpec> specs)
            return;

        foreach (CsvColumnSpec spec in specs)
        {
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = spec.Header,
                Binding = new Binding(spec.Path),
                Width = new DataGridLength(1, DataGridLengthUnitType.Star),
                MinWidth = spec.MinWidth,
            });
        }
    }

    /// <summary>True for a column this property created (custom cells bind by path prefix).</summary>
    private static bool IsGenerated(DataGridColumn column)
        => column is DataGridBoundColumn bound
           && bound.Binding is Binding binding
           && binding.Path is not null
           && binding.Path.Path.StartsWith("CustomCells[", StringComparison.Ordinal);
}
