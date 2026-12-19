using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Me71Tuner.Core.Logging;
using Me71Tuner.Core.Tuning;
using Microsoft.Win32;

namespace Me71Tuner.App;

public enum CompareView
{
    Edit,
    Difference,
    Values,
}

/// <summary>
/// Map editing tools modelled on TunerPro: range operations (set, add, %, interpolate, smooth, whole rows/columns),
/// undo/redo with a change log, Excel copy/paste, up to four compare files, logged data traced onto maps, graph
/// point dragging and overlays, and CSV export.
/// </summary>
public partial class MainWindow
{
    private EditHistory? _history;
    private string? _pendingEdit;
    private readonly List<CompareBin> _compares = [];
    private int _activeCompare = -1;
    private CompareView _compareView = CompareView.Edit;
    private readonly List<LogFile> _traceLogs = [];
    private string? _traceAverageColumn;
    private string? _overlayMap;
    private bool _fillingOverlay;

    private CompareBin? ActiveCompare => _activeCompare >= 0 && _activeCompare < _compares.Count ? _compares[_activeCompare] : null;

    /// <summary>Called when a file is opened: new history, no compare files or traces carried over.</summary>
    private void ResetEditingState()
    {
        _history = _session is null ? null : new EditHistory(_session.Working);
        _pendingEdit = null;
        _compares.Clear();
        _activeCompare = -1;
        _compareView = CompareView.Edit;
        _overlayMap = null;
        UpdateEditCommands();
    }

    /// <summary>Records whatever changed since the last step (called after every edit) and writes it to the change log.</summary>
    private void RecordHistory()
    {
        if (_history is null || _session is null)
        {
            return;
        }
        var step = _history.Record(_session, _pendingEdit ?? "Edit");
        _pendingEdit = null;
        if (step is not null)
        {
            WriteChangeLog(EditHistory.LogLine(step));
        }
        UpdateEditCommands();
    }

    private string ChangeLogPath() =>
        _projectPath is not null
            ? _projectPath.Replace(TuneProject.Extension, "", StringComparison.OrdinalIgnoreCase) + ".changes.log"
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppSettings.FolderName, "changes.log");

    private void WriteChangeLog(string line)
    {
        try
        {
            var path = ChangeLogPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, (_session is null ? "" : Path.GetFileName(_session.StockPath) + "  ") + line + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The log is a convenience; editing carries on without it.
        }
    }

    private void UpdateEditCommands()
    {
        if (!IsInitialized)
        {
            return;
        }
        UndoButton.IsEnabled = _history?.CanUndo == true;
        RedoButton.IsEnabled = _history?.CanRedo == true;
        UndoButton.ToolTip = _history?.NextUndo is { } u ? $"Undo: {u} (Ctrl+Z)" : "Nothing to undo";
        RedoButton.ToolTip = _history?.NextRedo is { } r ? $"Redo: {r} (Ctrl+Y)" : "Nothing to redo";
        UndoMenu.Header = _history?.NextUndo is { } u2 ? $"_Undo {u2}" : "_Undo";
        RedoMenu.Header = _history?.NextRedo is { } r2 ? $"_Redo {r2}" : "_Redo";
        var editable = _session is not null && _selectedMap is not null && _compareView == CompareView.Edit;
        foreach (var b in new UIElement[] { SetCellsButton, AddCellsButton, PercentCellsButton, InterpRowsButton, InterpColsButton, Interp2dButton, SmoothButton, PasteButton })
        {
            b.IsEnabled = editable;
        }
        CopyButton.IsEnabled = _session is not null && _selectedMap is not null;
        CompareViewCombo.IsEnabled = _compares.Count > 0;
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => StepHistory(undo: true);

    private void Redo_Click(object sender, RoutedEventArgs e) => StepHistory(undo: false);

    private void StepHistory(bool undo)
    {
        if (_session is null || _history is null)
        {
            return;
        }
        MapGrid.CancelEdit();
        var step = undo ? _history.Undo(_session) : _history.Redo(_session);
        if (step is null)
        {
            return;
        }
        WriteChangeLog(EditHistory.LogLine(step, undo ? "UNDO " : "REDO "));
        AfterPatchChange();
        ShowMap(_selectedMap);
        OnMapEdited();
        LinkedInfo.Text = (undo ? "Undone: " : "Redone: ") + step.Description + " (" + string.Join(", ", step.Maps) + ")";
    }

    /// <summary>The map cells picked in the table, as (row, column) of the map.</summary>
    private List<(int Row, int Col)> SelectedMapCells()
    {
        var marked = new List<(int Row, int Col)>();
        if (MapGrid.ItemsSource is not IList<MapRow> rows)
        {
            return marked;
        }
        foreach (var cell in MapGrid.SelectedCells)
        {
            if (cell.Item is not MapRow row || cell.Column is null)
            {
                continue;
            }
            var rowIndex = rows.IndexOf(row);
            var colIndex = cell.Column.DisplayIndex;
            if (rowIndex >= 0 && colIndex >= 0)
            {
                marked.Add(_gridTransposed ? (0, rowIndex) : (rowIndex, colIndex));
            }
        }
        return marked;
    }

    private void SelectMapCells(IEnumerable<(int Row, int Col)> cells)
    {
        if (MapGrid.ItemsSource is not IList<MapRow> rows)
        {
            return;
        }
        MapGrid.SelectedCells.Clear();
        foreach (var (r, c) in cells)
        {
            var (gr, gc) = _gridTransposed ? (c, 0) : (r, c);
            if (gr < rows.Count && gc < MapGrid.Columns.Count)
            {
                MapGrid.SelectedCells.Add(new DataGridCellInfo(rows[gr], MapGrid.Columns[gc]));
            }
        }
    }

    /// <summary>Runs a range tool on the selected cells, then updates linked maps, the table, graph and history.</summary>
    private void RunRange(string description, Func<string, List<(int Row, int Col)>, IReadOnlyList<CellChange>> op, bool needsSelection = true)
    {
        if (_session is null || _selectedMap is not { } name || _compareView != CompareView.Edit)
        {
            return;
        }
        MapGrid.CommitEdit(DataGridEditingUnit.Row, exitEditingMode: true);
        var cells = SelectedMapCells();
        if (needsSelection && cells.Count == 0)
        {
            MessageBox.Show(this, "Select cells in the table first (drag, or Shift/Ctrl-click).", description, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            var changes = op(name, cells);
            _pendingEdit = $"{description} on {name} ({changes.Count} cell{(changes.Count == 1 ? "" : "s")})";
            ApplyLinked(name, changes.Select(ch => (ch.Row, ch.Col, ch.New - ch.Old)).ToList());
            var linked = LinkedInfo.Text;
            ShowMap(name);
            SelectMapCells(cells);
            OnMapEdited();
            LinkedInfo.Text = $"{description}: {changes.Count} cell(s) changed." + (string.IsNullOrEmpty(linked) ? "" : " " + linked);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            MessageBox.Show(this, ex.Message, description, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private double? AskNumber(string title, string label, string initial = "")
    {
        var text = Prompt(title, label, initial);
        if (text is null)
        {
            return null;
        }
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var v)
            || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
        {
            return v;
        }
        MessageBox.Show(this, $"\"{text}\" isn't a number.", title, MessageBoxButton.OK, MessageBoxImage.Warning);
        return null;
    }

    private void SetCells_Click(object sender, RoutedEventArgs e)
    {
        if (AskNumber("Set cells", "Set the selected cells to:") is { } v)
        {
            RunRange("Set to " + v.ToString(CultureInfo.CurrentCulture), (m, cells) => MapEditing.Set(_session!, m, cells, v));
        }
    }

    private void AddCells_Click(object sender, RoutedEventArgs e)
    {
        if (AskNumber("Add to cells", "Add this amount to the selected cells (negative to subtract):") is { } v)
        {
            RunRange((v >= 0 ? "Add " : "Subtract ") + Math.Abs(v).ToString(CultureInfo.CurrentCulture), (m, cells) => MapEditing.Add(_session!, m, cells, v));
        }
    }

    private void PercentCells_Click(object sender, RoutedEventArgs e)
    {
        if (AskNumber("Change cells by %", "Change the selected cells by this percentage (for example 5 or -3):") is { } v)
        {
            RunRange($"Change by {v.ToString("+0.##;-0.##", CultureInfo.CurrentCulture)}%", (m, cells) => MapEditing.Percent(_session!, m, cells, v));
        }
    }

    private void InterpRows_Click(object sender, RoutedEventArgs e) =>
        RunRange("Interpolate along rows", (m, cells) => MapEditing.Interpolate(_session!, m, cells, InterpolateDirection.Rows));

    private void InterpCols_Click(object sender, RoutedEventArgs e) =>
        RunRange("Interpolate along columns", (m, cells) => MapEditing.Interpolate(_session!, m, cells, InterpolateDirection.Columns));

    private void Interp2d_Click(object sender, RoutedEventArgs e) =>
        RunRange("Interpolate the block from its corners", (m, cells) => MapEditing.Interpolate(_session!, m, cells, InterpolateDirection.Both));

    private void Smooth_Click(object sender, RoutedEventArgs e)
    {
        if (AskNumber("Smooth cells", "Smoothing strength from 0 (none) to 1 (full average of neighbours):", "0.5") is { } v)
        {
            RunRange($"Smooth ({v.ToString(CultureInfo.CurrentCulture)})", (m, cells) => MapEditing.Smooth(_session!, m, cells, v));
        }
    }

    private void SelectRows_Click(object sender, RoutedEventArgs e)
    {
        if (_session is not null && _selectedMap is { } m && SelectedMapCells() is { Count: > 0 } cells)
        {
            SelectMapCells(MapEditing.WholeRows(_session, m, cells));
        }
    }

    private void SelectColumns_Click(object sender, RoutedEventArgs e)
    {
        if (_session is not null && _selectedMap is { } m && SelectedMapCells() is { Count: > 0 } cells)
        {
            SelectMapCells(MapEditing.WholeColumns(_session, m, cells));
        }
    }

    private void CopyCells_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || _selectedMap is not { } name || !_session.TryGetTable(name, out var table))
        {
            return;
        }
        var cells = SelectedMapCells();
        if (cells.Count == 0)
        {
            cells = MapEditing.WholeRows(_session, name, Enumerable.Range(0, table.Rows).Select(r => (r, 0))).ToList();
        }
        var values = _session.ReadWorking(name);
        if (ActiveCompare is { } compare && _compareView != CompareView.Edit)
        {
            var theirs = compare.Read(_session, name);
            for (var r = 0; r < values.GetLength(0); r++)
            {
                for (var c = 0; c < values.GetLength(1); c++)
                {
                    values[r, c] = _compareView == CompareView.Difference ? values[r, c] - theirs[r, c] : theirs[r, c];
                }
            }
        }
        var text = MapEditing.ToTsv(values, cells, table.DecimalPlaces);
        if (_gridTransposed)
        {
            // Long curves are shown as a column, so copy them as one.
            text = string.Join("\r\n", text.TrimEnd().Split('\t')) + "\r\n";
        }
        Clipboard.SetText(text);
        LinkedInfo.Text = $"Copied {cells.Count} cell(s). Paste into Excel, or back into a map with Ctrl+V.";
    }

    private void PasteCells_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || _selectedMap is null || !Clipboard.ContainsText())
        {
            return;
        }
        double?[,] block;
        try
        {
            block = MapEditing.ParseBlock(Clipboard.GetText());
        }
        catch (ArgumentException ex)
        {
            MessageBox.Show(this, ex.Message, "Paste", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (_gridTransposed && block.GetLength(1) == 1)
        {
            // A pasted column goes along a curve shown as a column.
            var row = new double?[1, block.GetLength(0)];
            for (var i = 0; i < block.GetLength(0); i++)
            {
                row[0, i] = block[i, 0];
            }
            block = row;
        }
        var skipped = 0;
        RunRange("Paste", (m, cells) =>
        {
            var start = cells.Count == 0 ? (0, 0) : (cells.Min(c => c.Row), cells.Min(c => c.Col));
            var (changes, s) = MapEditing.Paste(_session!, m, block, start.Item1, start.Item2);
            skipped = s;
            return changes;
        }, needsSelection: false);
        if (skipped > 0)
        {
            LinkedInfo.Text += $" {skipped} pasted value(s) fell outside the map and were skipped.";
        }
    }

    private void MapGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || Keyboard.FocusedElement is TextBox)
        {
            return;
        }
        if (e.Key == Key.C)
        {
            e.Handled = true;
            CopyCells_Click(sender, e);
        }
        else if (e.Key == Key.V)
        {
            e.Handled = true;
            PasteCells_Click(sender, e);
        }
    }

    /// <summary>Handles Ctrl+Z / Ctrl+Y and Ctrl+1..4 (compare file); returns true when handled.</summary>
    private bool HandleEditKeys(KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || Keyboard.FocusedElement is TextBox)
        {
            return false;
        }
        switch (e.Key)
        {
            case Key.Z:
                StepHistory(undo: true);
                return true;
            case Key.Y:
                StepHistory(undo: false);
                return true;
            case Key.D1 or Key.D2 or Key.D3 or Key.D4:
                var i = e.Key - Key.D1;
                if (i < _compares.Count)
                {
                    _activeCompare = i;
                    ShowMap(_selectedMap);
                }
                return true;
            default:
                return false;
        }
    }

    private void GraphPointDragged(string name, int row, int col, double value)
    {
        if (_session is null)
        {
            return;
        }
        RunRange("Drag on graph", (m, _) => MapEditing.Set(_session, m, [(row, col)], value), needsSelection: false);
    }

    // ---- Compare files ----

    private void LoadCompare_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }
        if (_compares.Count >= CompareBin.MaxBins)
        {
            MessageBox.Show(this, $"Up to {CompareBin.MaxBins} compare files can be open. Clear them first.", "Compare", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dialog = new OpenFileDialog
        {
            Title = "Open a file to compare with (read with your XDF)",
            Filter = "ECU image (*.bin)|*.bin|All files (*.*)|*.*",
            InitialDirectory = Path.GetDirectoryName(_session.StockPath),
            Multiselect = true,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        foreach (var file in dialog.FileNames.Take(CompareBin.MaxBins - _compares.Count))
        {
            try
            {
                _compares.Add(CompareBin.Load(file, _session));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
                MessageBox.Show(this, ex.Message, "Compare", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        _activeCompare = _compares.Count - 1;
        if (_compareView == CompareView.Edit)
        {
            CompareViewCombo.SelectedIndex = 1;
        }
        ShowMap(_selectedMap);
        UpdateEditCommands();
    }

    private void CompareMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        CompareFilesMenu.Items.Clear();
        if (_compares.Count == 0)
        {
            CompareFilesMenu.Items.Add(new MenuItem { Header = "(none loaded)", IsEnabled = false });
            return;
        }
        for (var i = 0; i < _compares.Count; i++)
        {
            var index = i;
            var item = new MenuItem
            {
                Header = _compares[i].Name.Replace("_", "__"),
                InputGestureText = $"Ctrl+{i + 1}",
                IsChecked = i == _activeCompare,
                ToolTip = _compares[i].Path,
            };
            item.Click += (_, _) =>
            {
                _activeCompare = index;
                ShowMap(_selectedMap);
            };
            CompareFilesMenu.Items.Add(item);
        }
    }

    private void CompareView_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (CompareViewCombo is null || !IsInitialized)
        {
            return;
        }
        _compareView = CompareViewCombo.SelectedIndex switch
        {
            1 => CompareView.Difference,
            2 => CompareView.Values,
            _ => CompareView.Edit,
        };
        if (_session is not null)
        {
            ShowMap(_selectedMap);
        }
        UpdateEditCommands();
    }

    private void CompareViewMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } && int.TryParse(tag, out var index))
        {
            CompareViewCombo.SelectedIndex = index;
        }
    }

    private void CopyFromCompare_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || ActiveCompare is not { } compare || _selectedMap is not { } name)
        {
            MessageBox.Show(this, "Load a compare file first (Compare > Load compare file).", "Compare", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var cells = SelectedMapCells();
        if (cells.Count == 0)
        {
            MessageBox.Show(this, "Select the cells to copy from the compare file.", "Compare", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        // Copying works from any view: switch back to editing your file to show the result.
        _compareView = CompareView.Edit;
        CompareViewCombo.SelectedIndex = 0;
        RunRange($"Copy from {compare.Name}", (m, _) => compare.CopyCells(_session, m, cells), needsSelection: false);
    }

    private void CompareDifferences_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || ActiveCompare is not { } compare)
        {
            MessageBox.Show(this, "Load a compare file first (Compare > Load compare file).", "Compare", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var diffs = compare.Differences(_session);
        var text = diffs.Count == 0
            ? $"Every map in your XDF matches {compare.Name}."
            : $"{diffs.Count} map(s) differ from {compare.Name}:\n\n" + string.Join("\n", diffs.Select(d => $"{d.Map}: {d.Cells} cell(s)"));
        new HelpWindow("Maps that differ from " + compare.Name, text) { Owner = this }.Show();
    }

    private void ClearCompare_Click(object sender, RoutedEventArgs e)
    {
        _compares.Clear();
        _activeCompare = -1;
        CompareViewCombo.SelectedIndex = 0;
        ShowMap(_selectedMap);
        UpdateEditCommands();
    }

    // ---- Graph overlay ----

    private void ShowGraphExtras(string name, Me71Tuner.Core.Xdf.XdfTable table, double[,]? compareValues)
    {
        if (_session is null)
        {
            return;
        }
        // Overlay choices: maps of the same size (for example KFZW2 for KFZW).
        _fillingOverlay = true;
        OverlayCombo.Items.Clear();
        OverlayCombo.Items.Add("No overlay");
        var sameSize = _session.Maps
            .Where(m => m.IsAvailable && m.Map.Name != name && m.Table!.Rows == table.Rows && m.Table.Columns == table.Columns && table.Rows * table.Columns > 1)
            .Select(m => m.Map.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var n in sameSize)
        {
            OverlayCombo.Items.Add(n);
        }
        OverlayCombo.SelectedItem = _overlayMap is not null && sameSize.Contains(_overlayMap) ? _overlayMap : "No overlay";
        _fillingOverlay = false;

        if (OverlayCombo.SelectedItem is string overlay && overlay != "No overlay")
        {
            Graph.SetOverlay(_session.ReadWorking(overlay), overlay);
        }
        else if (compareValues is not null)
        {
            Graph.SetOverlay(compareValues, ActiveCompare!.Name);
        }
        Graph.SetTrace(TraceFor(name)?.Hits);
    }

    private void Overlay_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingOverlay || OverlayCombo is null || _session is null || _selectedMap is null)
        {
            return;
        }
        _overlayMap = OverlayCombo.SelectedItem is string s && s != "No overlay" ? s : null;
        if (_overlayMap is not null)
        {
            Graph.SetOverlay(_session.ReadWorking(_overlayMap), _overlayMap);
        }
        else
        {
            Graph.SetOverlay(ActiveCompare?.Read(_session, _selectedMap), ActiveCompare?.Name ?? "");
        }
    }

    // ---- Logged data on maps ----

    private void TraceLogs_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Logs to show on the maps", Filter = "Logs (*.csv)|*.csv|All files|*.*", Multiselect = true };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        _traceLogs.Clear();
        var problems = new List<string>();
        foreach (var file in dialog.FileNames)
        {
            try
            {
                _traceLogs.Add(LogFile.Load(file));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
                problems.Add(ex.Message);
            }
        }
        if (problems.Count > 0)
        {
            MessageBox.Show(this, string.Join("\n", problems), "Some logs couldn't be read", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        var columns = _traceLogs.SelectMany(l => l.Columns).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(c => !c.Equals("TimeStamp", StringComparison.OrdinalIgnoreCase)).ToList();
        var average = Prompt("Logged data on maps",
            "Optional: a logged value to average in each cell (for example wkr_x0 for knock, lamsoni_w for lambda). Leave empty for sample counts only.\n\nIn the logs: "
            + string.Join(", ", columns.Take(40)) + (columns.Count > 40 ? ", ..." : ""), "");
        _traceAverageColumn = string.IsNullOrWhiteSpace(average) ? null : columns.FirstOrDefault(c => c.Equals(average.Trim(), StringComparison.OrdinalIgnoreCase)) ?? average.Trim();
        ShowMap(_selectedMap);
        LinkedInfo.Text = $"{_traceLogs.Count} log(s) shown on maps: circles on the graph, underlined cells in the table (hover for counts).";
    }

    private void ClearTrace_Click(object sender, RoutedEventArgs e)
    {
        _traceLogs.Clear();
        _traceAverageColumn = null;
        ShowMap(_selectedMap);
    }

    private MapTrace? TraceFor(string name)
    {
        if (_session is null || _traceLogs.Count == 0 || !_session.TryGetTable(name, out var table) || table.Rows * table.Columns < 2)
        {
            return null;
        }
        var log = _traceLogs[0];
        var x = table.Columns > 1 ? LogTrace.GuessColumn(log, table.XAxis?.Units) : null;
        var y = table.Rows > 1 ? LogTrace.GuessColumn(log, table.YAxis?.Units) : null;
        if ((table.Columns > 1 && x is null) || (table.Rows > 1 && y is null))
        {
            return null;
        }
        var trace = LogTrace.Build(_session, name, _traceLogs, x, y, _traceAverageColumn);
        return trace.Samples == 0 ? null : trace;
    }

    private static string? TraceText(MapTrace trace, int r, int c)
    {
        var hits = trace.Hits[r, c];
        if (hits == 0)
        {
            return null;
        }
        return $"Logged: {hits} sample(s) ({trace.XColumn ?? "-"} / {trace.YColumn ?? "-"})"
            + (trace.Average is { } avg && !double.IsNaN(avg[r, c]) ? $", average {trace.AverageColumn} {avg[r, c].ToString("0.###", CultureInfo.CurrentCulture)}" : "");
    }

    // ---- Export ----

    private void ExportMap_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || _selectedMap is not { } name)
        {
            return;
        }
        ExportCsv(name + ".csv", MapEditing.ToCsv(_session, name));
    }

    private void ExportChanged_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }
        var changed = _session.Changes();
        if (changed.Count == 0)
        {
            MessageBox.Show(this, "No maps have changed yet.", "Export", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var sb = new StringBuilder();
        foreach (var (map, _) in changed)
        {
            sb.Append(MapEditing.ToCsv(_session, map)).Append("\r\n");
        }
        ExportCsv(Path.GetFileNameWithoutExtension(_session.StockPath) + "-changed-maps.csv", sb.ToString());
    }

    private void ExportCsv(string fileName, string content)
    {
        var dialog = new SaveFileDialog { Title = "Export to CSV", Filter = "CSV (*.csv)|*.csv|Text (*.txt)|*.txt", FileName = fileName };
        if (dialog.ShowDialog(this) == true)
        {
            File.WriteAllText(dialog.FileName, content);
            LinkedInfo.Text = "Exported " + dialog.FileName;
        }
    }
}
