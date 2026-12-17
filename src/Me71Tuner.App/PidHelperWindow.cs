using System.Data;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Me71Tuner.Core.Logging;
using Me71Tuner.Core.Tuning;

namespace Me71Tuner.App;

/// <summary>
/// A scratch copy of one boost map. Fill it by typing, from a few rpm points, or from logged duty plus your
/// margin, check it, then write it to the real map. The real map isn't touched until "Write to map".
/// </summary>
public sealed class PidHelperWindow : Window
{
    private readonly TuneSession _session;
    private readonly BoostReport? _boost;
    private readonly Action _afterWrite;
    private readonly ComboBox _map = new() { Width = 140 };
    private readonly TextBlock _axes = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 6) };
    private readonly DataGrid _grid = new()
    {
        AutoGenerateColumns = false,
        CanUserAddRows = false,
        CanUserDeleteRows = false,
        CanUserSortColumns = false,
        HeadersVisibility = DataGridHeadersVisibility.Column,
    };
    private readonly TextBox _anchors = new() { Width = 260, ToolTip = "rpm=value pairs, e.g. 2500=25, 4000=18, 6000=12" };
    private readonly ComboBox _anchorTarget = new() { Width = 150 };
    private readonly TextBox _margin = new() { Width = 50, Text = "0" };
    private readonly TextBox _scale = new() { Width = 50, Text = "0" };
    private readonly Button _fromLogs;
    private readonly TextBlock _status = new() { Margin = new Thickness(0, 6, 0, 0) };
    private DataTable _table = new();
    private double[,] _current = new double[0, 0];
    private IReadOnlyList<double> _rowAxis = [];
    private IReadOnlyList<double> _colAxis = [];
    private bool _rpmOnRows;
    private bool _syncing;

    public PidHelperWindow(TuneSession session, BoostReport? boost, Action afterWrite)
    {
        _session = session;
        _boost = boost;
        _afterWrite = afterWrite;
        Title = "PID helper (scratch copy of a boost map)";
        Width = 1000;
        Height = 720;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new DockPanel { Margin = new Thickness(12) };
        var top = new StackPanel();
        var mapRow = new WrapPanel();
        mapRow.Children.Add(new TextBlock { Text = "Map:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        mapRow.Children.Add(_map);
        mapRow.Children.Add(Button("Reset to map values", (_, _) => LoadMap()));
        top.Children.Add(mapRow);
        top.Children.Add(_axes);

        var anchorRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        anchorRow.Children.Add(Label("rpm points:"));
        anchorRow.Children.Add(_anchors);
        anchorRow.Children.Add(Label("for"));
        anchorRow.Children.Add(_anchorTarget);
        anchorRow.Children.Add(Button("Fill between points", FillAnchors_Click));
        top.Children.Add(anchorRow);

        var logRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        logRow.Children.Add(Label("Logged holding duty plus"));
        logRow.Children.Add(_margin);
        logRow.Children.Add(Label("duty points"));
        _fromLogs = Button("Fill from logs (KFLDIMX)", FillFromLogs_Click);
        logRow.Children.Add(_fromLogs);
        logRow.Children.Add(Label("   Change every cell by"));
        logRow.Children.Add(_scale);
        logRow.Children.Add(Label("%"));
        logRow.Children.Add(Button("Scale scratch copy", Scale_Click));
        top.Children.Add(logRow);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var write = Button("Write to map", Write_Click);
        write.FontWeight = FontWeights.SemiBold;
        bottom.Children.Add(write);
        bottom.Children.Add(new Button { Content = "Close", IsCancel = true, Padding = new Thickness(12, 2, 12, 2), Margin = new Thickness(8, 0, 0, 0) });
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(_status);
        root.Children.Add(_grid);
        Content = root;

        _grid.CellEditEnding += (_, _) => Dispatcher.BeginInvoke(UpdateStatus);
        foreach (var name in PidHelper.Maps.Where(m => session.TryGetTable(m, out var t) && t.Rows * t.Columns > 1))
        {
            _map.Items.Add(name);
        }
        _map.SelectionChanged += (_, _) =>
        {
            if (!_syncing)
            {
                LoadMap();
            }
        };
        if (_map.Items.Count > 0)
        {
            _map.SelectedIndex = 0;
        }
        else
        {
            _status.Text = "None of the boost PID maps are in this definition.";
        }
    }

    private static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0) };

    private static Button Button(string text, RoutedEventHandler click)
    {
        var b = new Button { Content = text, Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(6, 0, 0, 0) };
        b.Click += click;
        return b;
    }

    private string MapName => _map.SelectedItem as string ?? "";

    private void LoadMap()
    {
        if (!_session.TryGetTable(MapName, out var table))
        {
            return;
        }
        _current = _session.ReadWorking(MapName);
        _rowAxis = _session.YAxis(MapName);
        _colAxis = _session.XAxis(MapName);
        var rowUnits = table.YAxis?.Units ?? "";
        var colUnits = table.XAxis?.Units ?? "";
        _rpmOnRows = PidHelper.IsRpmAxis(rowUnits) && table.Rows > 1;
        var rpmOnCols = !_rpmOnRows && PidHelper.IsRpmAxis(colUnits);
        _axes.Text = $"{MapName}: {table.Description}\nRows: {(table.Rows > 1 ? rowUnits : "-")}   Columns: {colUnits}   Values: {table.Units}" +
                     (_rpmOnRows || rpmOnCols ? "" : "\n(Neither axis is rpm, so rpm points can't be used on this map.)");

        _table = new DataTable();
        _table.Columns.Add("axis", typeof(string));
        for (var c = 0; c < table.Columns; c++)
        {
            _table.Columns.Add("c" + c, typeof(double));
        }
        for (var r = 0; r < table.Rows; r++)
        {
            var row = _table.NewRow();
            row["axis"] = r < _rowAxis.Count ? _rowAxis[r].ToString("0.##", CultureInfo.CurrentCulture) : (r + 1).ToString(CultureInfo.CurrentCulture);
            for (var c = 0; c < table.Columns; c++)
            {
                row["c" + c] = Math.Round(_current[r, c], 4);
            }
            _table.Rows.Add(row);
        }
        _grid.Columns.Clear();
        _grid.Columns.Add(new DataGridTextColumn { Header = rowUnits.Length > 0 && table.Rows > 1 ? rowUnits : "", Binding = new Binding("axis"), IsReadOnly = true });
        for (var c = 0; c < table.Columns; c++)
        {
            var header = c < _colAxis.Count ? _colAxis[c].ToString("0.##", CultureInfo.CurrentCulture) : (c + 1).ToString(CultureInfo.CurrentCulture);
            _grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding("c" + c) { StringFormat = "0.###" } });
        }
        _grid.ItemsSource = _table.DefaultView;

        _anchorTarget.Items.Clear();
        _anchorTarget.Items.Add("every row/column");
        var others = _rpmOnRows ? _colAxis : _rowAxis;
        var otherUnits = _rpmOnRows ? colUnits : rowUnits;
        if (others.Count > 1)
        {
            foreach (var v in others)
            {
                _anchorTarget.Items.Add($"{v:0.##} {otherUnits}");
            }
        }
        _anchorTarget.SelectedIndex = 0;
        _fromLogs.IsEnabled = MapName == "KFLDIMX" && _boost is { HoldingDuty.Count: > 0 };
        _fromLogs.ToolTip = _fromLogs.IsEnabled ? null : "Needs KFLDIMX selected and logs with N75 duty (load logs in the logs window first)";
        UpdateStatus();
    }

    private double[,] Scratch()
    {
        var grid = new double[_table.Rows.Count, _table.Columns.Count - 1];
        for (var r = 0; r < _table.Rows.Count; r++)
        {
            for (var c = 0; c < grid.GetLength(1); c++)
            {
                grid[r, c] = _table.Rows[r]["c" + c] is double d ? d : _current[r, c];
            }
        }
        return grid;
    }

    private void SetScratch(double[,] grid)
    {
        for (var r = 0; r < grid.GetLength(0); r++)
        {
            for (var c = 0; c < grid.GetLength(1); c++)
            {
                _table.Rows[r]["c" + c] = Math.Round(grid[r, c], 4);
            }
        }
        UpdateStatus();
    }

    private void FillAnchors_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var anchors = PidHelper.ParseAnchors(_anchors.Text);
            var rpmAxis = _rpmOnRows ? _rowAxis : _colAxis;
            var table = _session.Get(MapName).Table!;
            if (!_rpmOnRows && !PidHelper.IsRpmAxis(table.XAxis?.Units ?? ""))
            {
                _status.Text = "This map has no rpm axis.";
                return;
            }
            var grid = Scratch();
            PidHelper.FillAlongRpm(grid, rpmAxis, _rpmOnRows, anchors, _anchorTarget.SelectedIndex > 0 ? _anchorTarget.SelectedIndex - 1 : null);
            SetScratch(grid);
        }
        catch (FormatException ex)
        {
            _status.Text = ex.Message;
        }
    }

    private void FillFromLogs_Click(object sender, RoutedEventArgs e)
    {
        if (_boost is null || !TryRead(_margin.Text, out var margin))
        {
            _status.Text = "Enter a margin in duty points (0 for none).";
            return;
        }
        var grid = Scratch();
        var filled = _rpmOnRows
            ? PidHelper.FillFromHoldingDuty(grid, _rowAxis, _colAxis, true, _boost.HoldingDuty, margin)
            : PidHelper.FillFromHoldingDuty(grid, _colAxis, _rowAxis, false, _boost.HoldingDuty, margin);
        SetScratch(grid);
        var count = filled.Cast<bool>().Count(f => f);
        _status.Text = $"{count} cells filled from logged holding duty{(margin != 0 ? $" {margin:+0.#;-0.#} points" : "")}. Cells with no logged data nearby were left as they were. "
                       + DifferenceText();
    }

    private void Scale_Click(object sender, RoutedEventArgs e)
    {
        if (!TryRead(_scale.Text, out var percent) || percent <= -100)
        {
            _status.Text = "Enter a percentage above -100.";
            return;
        }
        var grid = Scratch();
        for (var r = 0; r < grid.GetLength(0); r++)
        {
            for (var c = 0; c < grid.GetLength(1); c++)
            {
                grid[r, c] *= 1 + (percent / 100);
            }
        }
        SetScratch(grid);
    }

    private void Write_Click(object sender, RoutedEventArgs e)
    {
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        var grid = Scratch();
        var changes = Differences(grid);
        if (changes.Count == 0)
        {
            _status.Text = "The scratch copy matches the map; nothing to write.";
            return;
        }
        if (MessageBox.Show(this, $"Write {changes.Count} changed cells into {MapName}? You can still revert the map to stock before saving.",
                "PID helper", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }
        var clipped = 0;
        foreach (var (r, c) in changes)
        {
            try
            {
                _session.SetValue(MapName, r, c, grid[r, c]);
            }
            catch (ArgumentOutOfRangeException)
            {
                clipped++;
            }
        }
        _afterWrite();
        _syncing = true;
        LoadMap();
        _syncing = false;
        _status.Text = $"Wrote {changes.Count - clipped} cells to {MapName}." + (clipped > 0 ? $" {clipped} were outside what the map can store and were skipped." : "");
    }

    private List<(int Row, int Col)> Differences(double[,] grid)
    {
        var list = new List<(int, int)>();
        for (var r = 0; r < grid.GetLength(0); r++)
        {
            for (var c = 0; c < grid.GetLength(1); c++)
            {
                if (Math.Abs(grid[r, c] - _current[r, c]) > 1e-6)
                {
                    list.Add((r, c));
                }
            }
        }
        return list;
    }

    private string DifferenceText() => $"{Differences(Scratch()).Count} cells differ from the map.";

    private void UpdateStatus() => _status.Text = DifferenceText() + " Nothing is written until you press Write to map.";

    private static bool TryRead(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
        || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}
