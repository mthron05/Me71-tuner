using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Me71Tuner.Core.Logging;
using Me71Tuner.Core.Tuning;
using Microsoft.Win32;

namespace Me71Tuner.App;

/// <summary>
/// Assisted cold start tuning: the start, after-start and warm-up maps in the order the ECU uses them, a
/// scale-by-coolant-temperature tool that edits every copy of a map together, the ethanol/KRKTE picture, and a
/// cold start log check. You enter every factor; nothing is chosen for you.
/// </summary>
public sealed class ColdStartWindow : Window
{
    private readonly TuneSession _session;
    private readonly Action<string> _openInEditor;
    private IReadOnlyList<ColdStartEntry> _entries = [];
    private readonly ListBox _list = new() { Width = 300 };
    private readonly TextBlock _fuelStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _ethanol = new() { Width = 60 };
    private readonly TextBlock _about = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _preview = new()
    {
        IsReadOnly = true,
        FontFamily = new FontFamily("Consolas"),
        FontSize = 11,
        Height = 170,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private readonly ComboBox _axis = new() { Width = 260 };
    private readonly TextBox _points = new()
    {
        AcceptsReturn = true,
        Height = 110,
        Width = 200,
        FontFamily = new FontFamily("Consolas"),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private readonly CheckBox _aboveOne = new() { Content = "Only scale the part above 1.0 (for factors where 1.0 means no extra fuel)", Margin = new Thickness(0, 4, 0, 0) };
    private readonly CheckBox _allCopies = new() { Content = "Change every copy of the map together (_0_A, _1_A…)", IsChecked = true, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Button _syncButton;
    private readonly ComboBox _wideband = new() { Width = 200 };
    private readonly TextBox _logReport = new()
    {
        IsReadOnly = true,
        TextWrapping = TextWrapping.Wrap,
        Height = 150,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private LogFile? _log;
    private ColdStartReport? _report;

    /// <summary>What was changed, for the main window's status line.</summary>
    public List<string> Changes { get; } = [];

    public string PointsText => _points.Text;

    public double? EthanolPercent =>
        double.TryParse(_ethanol.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    public ColdStartWindow(TuneSession session, string? points, double? ethanolPercent, Action<string> openInEditor)
    {
        _session = session;
        _openInEditor = openInEditor;
        Title = "Cold start tuning";
        Width = 1050;
        Height = 820;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _points.Text = points ?? "";
        _ethanol.Text = ethanolPercent?.ToString("0.#", CultureInfo.InvariantCulture) ?? "";

        var root = new DockPanel { Margin = new Thickness(12) };

        // Fuel and ethanol picture.
        var top = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        var ethanolRow = new StackPanel { Orientation = Orientation.Horizontal };
        ethanolRow.Children.Add(new TextBlock { Text = "Ethanol content % (empty for gasoline): ", VerticalAlignment = VerticalAlignment.Center });
        ethanolRow.Children.Add(_ethanol);
        ethanolRow.Children.Add(Button("Update", (_, _) => RefreshFuel()));
        top.Children.Add(ethanolRow);
        top.Children.Add(_fuelStatus);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(new GroupBox { Header = "Fuel and ethanol", Content = top, Padding = new Thickness(6), Margin = new Thickness(0, 0, 0, 8) }.Docked(Dock.Top));

        // Close button.
        var close = new Button { Content = "Close", IsCancel = true, Padding = new Thickness(12, 2, 12, 2), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        close.Click += (_, _) => Close();
        root.Children.Add(close.Docked(Dock.Bottom));

        // Map list on the left.
        _list.SelectionChanged += (_, _) => ShowSelected();
        var left = new DockPanel { Margin = new Thickness(0, 0, 10, 0) };
        left.Children.Add(new TextBlock { Text = "Maps in the order the ECU uses them", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) }.Docked(Dock.Top));
        left.Children.Add(_list);
        root.Children.Add(left.Docked(Dock.Left));

        // Right: details, scale tool, log check.
        var right = new StackPanel();
        right.Children.Add(_about);
        var open = Button("Open in the map editor", (_, _) =>
        {
            if (Selected is { Found: true } entry)
            {
                _openInEditor(entry.Copies[0]);
                Close();
            }
        });
        right.Children.Add(open);
        right.Children.Add(_preview);

        var scale = new StackPanel();
        scale.Children.Add(Note("Enter \"coolant °C  factor\" pairs, one per line (for example \"-20 1.4\"). Each cell is multiplied by the factor "
            + "at its temperature, interpolated between your points and held flat past the ends. You choose every factor."));
        var scaleRow = new StackPanel { Orientation = Orientation.Horizontal };
        scaleRow.Children.Add(_points);
        var scaleOptions = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
        scaleOptions.Children.Add(new TextBlock { Text = "Temperature axis:" });
        scaleOptions.Children.Add(_axis);
        scaleOptions.Children.Add(_aboveOne);
        scaleOptions.Children.Add(_allCopies);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Button("Preview", (_, _) => Preview()));
        buttons.Children.Add(Button("Apply to the selected map", (_, _) => Apply()));
        _syncButton = Button("Make the copies match the first", (_, _) => SyncCopies());
        buttons.Children.Add(_syncButton);
        scaleOptions.Children.Add(buttons);
        scaleRow.Children.Add(scaleOptions);
        scale.Children.Add(scaleRow);
        right.Children.Add(new GroupBox { Header = "Scale by coolant temperature", Content = scale, Padding = new Thickness(6), Margin = new Thickness(0, 8, 0, 0) });

        var logPanel = new StackPanel();
        logPanel.Children.Add(Note("Log from key-on with a cold engine (nmot_w, tmot, plus lamsoni_w/lamsbg_w, fr_w or a wideband). The check shows "
            + "cranking time, flare, dips or stalls, and the logged fuel error by coolant band. You can copy that error into the factor box, "
            + "review it, and apply it yourself."));
        var logButtons = new StackPanel { Orientation = Orientation.Horizontal };
        logButtons.Children.Add(Button("Load cold start log…", (_, _) => LoadLog()));
        logButtons.Children.Add(new TextBlock { Text = "Wideband column: ", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 4, 0) });
        _wideband.SelectionChanged += (_, _) => AnalyzeLog();
        logButtons.Children.Add(_wideband);
        logButtons.Children.Add(Button("Copy fuel error into the factor box", (_, _) => UseLogPoints()));
        logPanel.Children.Add(logButtons);
        logPanel.Children.Add(_logReport);
        right.Children.Add(new GroupBox { Header = "Cold start log check", Content = logPanel, Padding = new Thickness(6), Margin = new Thickness(0, 8, 0, 0) });

        root.Children.Add(new ScrollViewer { Content = right, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;

        RefreshList();
        RefreshFuel();
    }

    private ColdStartEntry? Selected => _list.SelectedItem is ListBoxItem { Tag: ColdStartEntry e } ? e : null;

    private void RefreshList()
    {
        var keep = Selected?.Map.Name;
        _entries = ColdStart.Find(_session);
        _list.Items.Clear();
        foreach (var phase in _entries.GroupBy(e => e.Map.Phase))
        {
            _list.Items.Add(new ListBoxItem { Content = ColdStart.PhaseName(phase.Key), FontWeight = FontWeights.SemiBold, IsEnabled = false });
            foreach (var entry in phase)
            {
                var changed = entry.Copies.Sum(c => _session.ChangedCellCount(c));
                var label = "   " + entry.Map.Name
                    + (entry.Copies.Count > 1 ? $" ({entry.Copies.Count} copies)" : "")
                    + (!entry.Found ? "  (not in your XDF)" : "")
                    + (changed > 0 ? $"  • {changed} changed" : "")
                    + (!entry.CopiesMatch ? "  • copies differ" : "");
                var item = new ListBoxItem { Content = label, Tag = entry, IsEnabled = entry.Found };
                if (!entry.Found)
                {
                    item.Foreground = (Brush)FindResource("DisabledTextBrush");
                }
                _list.Items.Add(item);
                if (entry.Map.Name == keep)
                {
                    _list.SelectedItem = item;
                }
            }
        }
        if (_list.SelectedItem is null)
        {
            _list.SelectedItem = _list.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is ColdStartEntry { Found: true });
        }
    }

    private void RefreshFuel()
    {
        try
        {
            _fuelStatus.Text = ColdStart.FuelStatus(_session, EthanolPercent);
        }
        catch (ArgumentException ex)
        {
            _fuelStatus.Text = ex.Message;
        }
    }

    private void ShowSelected()
    {
        _axis.Items.Clear();
        if (Selected is not { Found: true } entry)
        {
            _about.Text = "";
            _preview.Text = "";
            return;
        }
        var name = entry.Copies[0];
        _session.TryGetTable(name, out var table);
        var sheet = FunctionSheet.Find(entry.Map.Name);
        _about.Text = $"{entry.Map.Name}: {entry.Map.What}"
            + (entry.Map.SheetPage is { } page ? $"\nBosch function sheet page {page}." : sheet?.Page is { } p ? $"\nBosch function sheet page {p}." : "")
            + (entry.Copies.Count > 1 ? $"\nYour XDF has {entry.Copies.Count} copies: {string.Join(", ", entry.Copies)}. "
                + (entry.CopiesMatch ? "They match now." : "They don't match now; which one the ECU reads depends on its coding, so keep them equal unless you know.") : "");
        foreach (var axis in ColdStart.TemperatureAxes(table))
        {
            var units = axis == TemperatureAxis.Columns ? table.XAxis?.Units : table.YAxis?.Units;
            _axis.Items.Add(new ComboBoxItem
            {
                Content = axis == TemperatureAxis.Columns ? $"Columns (X axis, {units})" : $"Rows (Y axis, {units})",
                Tag = axis,
            });
        }
        if (_axis.Items.Count == 0)
        {
            _axis.Items.Add(new ComboBoxItem { Content = "No temperature axis: scale it in the map editor", Tag = TemperatureAxis.None });
        }
        _axis.SelectedIndex = 0;
        _syncButton.IsEnabled = !entry.CopiesMatch;
        _preview.Text = Grid(name, null);
    }

    private string Grid(string name, IReadOnlyList<TemperaturePoint>? points)
    {
        _session.TryGetTable(name, out var table);
        var values = _session.ReadWorking(name);
        var x = _session.XAxis(name);
        var y = _session.YAxis(name);
        var axis = (_axis.SelectedItem as ComboBoxItem)?.Tag as TemperatureAxis? ?? TemperatureAxis.None;
        var sb = new StringBuilder();
        sb.Append($"{name}  ({table.Units})  rows: {table.YAxis?.Units}  columns: {table.XAxis?.Units}\n");
        sb.Append("        ");
        for (var c = 0; c < table.Columns; c++)
        {
            sb.Append((x.Count > c ? x[c] : c).ToString("0.##", CultureInfo.InvariantCulture).PadLeft(points is null ? 8 : 16));
        }
        sb.Append('\n');
        for (var r = 0; r < table.Rows; r++)
        {
            sb.Append((table.Rows > 1 && y.Count > r ? y[r] : 0).ToString("0.##", CultureInfo.InvariantCulture).PadLeft(8));
            for (var c = 0; c < table.Columns; c++)
            {
                var v = values[r, c];
                if (points is null || axis == TemperatureAxis.None)
                {
                    sb.Append(v.ToString("0.###", CultureInfo.InvariantCulture).PadLeft(points is null ? 8 : 16));
                }
                else
                {
                    var f = ColdStart.FactorAt(points, axis == TemperatureAxis.Columns ? x[c] : y[r]);
                    var target = _aboveOne.IsChecked == true ? (v > 1 ? 1 + ((v - 1) * f) : v) : v * f;
                    sb.Append($"{v.ToString("0.###", CultureInfo.InvariantCulture)}>{target.ToString("0.###", CultureInfo.InvariantCulture)}".PadLeft(16));
                }
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    private bool TryPoints(out IReadOnlyList<TemperaturePoint> points)
    {
        try
        {
            points = ColdStart.ParsePoints(_points.Text);
            return true;
        }
        catch (ArgumentException ex)
        {
            Warn(ex.Message);
            points = [];
            return false;
        }
    }

    private void Preview()
    {
        if (Selected is { Found: true } entry && TryPoints(out var points))
        {
            _preview.Text = "Preview (now > after), nothing written yet:\n" + Grid(entry.Copies[0], points);
        }
    }

    private void Apply()
    {
        if (Selected is not { Found: true } entry || !TryPoints(out var points))
        {
            return;
        }
        var axis = (_axis.SelectedItem as ComboBoxItem)?.Tag as TemperatureAxis? ?? TemperatureAxis.None;
        if (axis == TemperatureAxis.None)
        {
            Warn("This map has no temperature axis. Edit it in the map editor instead.");
            return;
        }
        var copies = _allCopies.IsChecked == true ? entry.Copies : entry.Copies.Take(1).ToList();
        var text = $"Scale {string.Join(" and ", copies)} by your {points.Count} temperature factor(s)?";
        if (MessageBox.Show(this, text, Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }
        try
        {
            Changes.AddRange(ColdStart.Scale(_session, copies, axis, points, _aboveOne.IsChecked == true).Notes);
        }
        catch (InvalidOperationException ex)
        {
            Warn(ex.Message);
        }
        RefreshList();
        ShowSelected();
    }

    private void SyncCopies()
    {
        if (Selected is not { Found: true } entry || entry.Copies.Count < 2)
        {
            return;
        }
        if (MessageBox.Show(this, $"Copy {entry.Copies[0]} into {string.Join(", ", entry.Copies.Skip(1))}?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }
        var n = ColdStart.SyncCopies(_session, entry.Copies);
        Changes.Add($"{string.Join(", ", entry.Copies.Skip(1))} set equal to {entry.Copies[0]} ({n} cells).");
        RefreshList();
        ShowSelected();
    }

    private void LoadLog()
    {
        var dialog = new OpenFileDialog { Title = "Cold start log (from key-on)", Filter = "Logs (*.csv)|*.csv|All files|*.*" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        try
        {
            _log = LogFile.Load(dialog.FileName);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            Warn(ex.Message);
            return;
        }
        _wideband.Items.Clear();
        _wideband.Items.Add("(none)");
        foreach (var column in _log.Columns.Where(c => !c.Equals("TimeStamp", StringComparison.OrdinalIgnoreCase)))
        {
            _wideband.Items.Add(column);
        }
        _wideband.SelectedIndex = 0;
        AnalyzeLog();
    }

    private void AnalyzeLog()
    {
        if (_log is null)
        {
            return;
        }
        var wideband = _wideband.SelectedIndex > 0 ? _wideband.SelectedItem as string : null;
        _report = ColdStartAnalyzer.Analyze(_log, wideband);
        var sb = new StringBuilder();
        foreach (var f in _report.Findings)
        {
            sb.AppendLine((f.Severity == LogSeverity.Warning ? "! " : "• ") + f.Text);
        }
        if (_report.Bands.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Coolant band     samples  lambda  wanted  trim   fuel error");
            foreach (var b in _report.Bands)
            {
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0,5:0} to {1,4:0} °C {2,8} {3,7} {4,7} {5,6} {6,8}",
                    b.FromC, b.ToC, b.Samples, Fmt(b.LambdaMeasured), Fmt(b.LambdaWanted), Fmt(b.Trim), b.FuelError is { } e ? "×" + e.ToString("0.00", CultureInfo.InvariantCulture) : "-"));
            }
        }
        _logReport.Text = sb.ToString();
    }

    private static string Fmt(double? v) => v?.ToString("0.00", CultureInfo.InvariantCulture) ?? "-";

    private void UseLogPoints()
    {
        if (_report is null)
        {
            Warn("Load a cold start log first.");
            return;
        }
        var points = ColdStartAnalyzer.AsPoints(_report);
        if (points.Count == 0)
        {
            Warn("The log has no fuel error to copy (it needs lambda or fuel trim).");
            return;
        }
        _points.Text = string.Join("\n", points.Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.TempC:0.#} {p.Factor:0.###}")));
        _preview.Text = "The factor box now holds the logged fuel error per coolant band. Review it, pick the map it belongs in, Preview, then Apply.";
    }

    private void Warn(string text) => MessageBox.Show(this, text, Title, MessageBoxButton.OK, MessageBoxImage.Warning);

    private static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };

    private static Button Button(string text, RoutedEventHandler click)
    {
        var b = new Button { Content = text, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 6, 8, 0), HorizontalAlignment = HorizontalAlignment.Left };
        b.Click += click;
        return b;
    }
}

internal static class DockExtensions
{
    public static T Docked<T>(this T element, Dock dock)
        where T : UIElement
    {
        DockPanel.SetDock(element, dock);
        return element;
    }
}
