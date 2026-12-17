using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Me71Tuner.Core.Checksums;
using Me71Tuner.Core.Tuning;
using Me71Tuner.Core.Xdf;
using Microsoft.Win32;

namespace Me71Tuner.App;

public partial class MainWindow : Window
{
    /// <summary>One-row maps wider than this are shown as a column, so curves like MLHFM (512 points) stay readable.</summary>
    private const int TransposeAboveColumns = 20;

    private readonly AppSettings _settings = AppSettings.Load();
    private TuneSession? _session;
    private bool _stockChecksumsVerified;
    private string? _selectedMap;
    private string? _lastSavedPath;
    private IReadOnlyList<SafetyFinding> _findings = [];

    public MainWindow()
    {
        InitializeComponent();
        UpdateChecksumStatus();
    }

    private async void OpenStock_Click(object sender, RoutedEventArgs e)
    {
        var binDialog = new OpenFileDialog
        {
            Title = "Open a STOCK read of your 8D0907551M",
            Filter = "ECU image (*.bin)|*.bin|All files (*.*)|*.*",
            FileName = _settings.LastStockPath ?? "",
        };
        if (binDialog.ShowDialog(this) != true)
        {
            return;
        }

        var xdfDialog = new OpenFileDialog
        {
            Title = "Open the matching definition (.xdf) for this exact software version",
            Filter = "TunerPro definition (*.xdf)|*.xdf",
            FileName = _settings.LastXdfPath ?? "",
        };
        if (xdfDialog.ShowDialog(this) != true)
        {
            return;
        }

        TuneSession session;
        try
        {
            session = TuneSession.Open(binDialog.FileName, XdfParser.Load(xdfDialog.FileName));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or System.Xml.XmlException)
        {
            MessageBox.Show(this, ex.Message, "Can't open this file", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        _settings.LastStockPath = binDialog.FileName;
        _settings.LastXdfPath = xdfDialog.FileName;
        _settings.Save();

        _stockChecksumsVerified = false;
        if (Me7Sum() is { } tool)
        {
            ChecksumStatus.Text = "Checking stock checksums...";
            try
            {
                var result = await ChecksumGate.VerifyStockAsync(tool, binDialog.FileName);
                if (!result.Ok)
                {
                    MessageBox.Show(this,
                        "This file's checksums don't pass, so it isn't a clean stock file. Start from an untouched read of your ECU.\n\n" + result.Output,
                        "Not a clean stock file", MessageBoxButton.OK, MessageBoxImage.Error);
                    UpdateChecksumStatus();
                    return;
                }
                _stockChecksumsVerified = true;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                MessageBox.Show(this, "ME7Sum couldn't run: " + ex.Message, "Checksum check failed", MessageBoxButton.OK, MessageBoxImage.Error);
                UpdateChecksumStatus();
                return;
            }
        }

        _session = session;
        _selectedMap = null;
        _lastSavedPath = null;
        FileStatus.Text = $"{Path.GetFileName(session.StockPath)}  |  {session.Identification}  |  definition {session.Definition.Title}";
        BuildTree();
        ShowMap(null);
        RefreshFindings();
        UpdateChecksumStatus();
    }

    private void BuildTree()
    {
        MapTree.Items.Clear();
        if (_session is null)
        {
            return;
        }
        foreach (var group in _session.Maps.GroupBy(m => m.Map.Group))
        {
            var groupItem = new TreeViewItem { Header = EssentialMaps.DisplayName(group.Key), IsExpanded = true, FontWeight = FontWeights.SemiBold };
            foreach (var map in group)
            {
                groupItem.Items.Add(new TreeViewItem
                {
                    Header = TreeLabel(map),
                    Tag = map.Map.Name,
                    FontWeight = FontWeights.Normal,
                    Foreground = map.IsAvailable ? Brushes.Black : Brushes.Gray,
                    ToolTip = map.IsAvailable ? $"{map.Map.Purpose}. Change when: {map.Map.ChangeWhen}." : map.Problem,
                });
            }
            MapTree.Items.Add(groupItem);
        }
    }

    private string TreeLabel(ResolvedMap map)
    {
        if (!map.IsAvailable)
        {
            return $"{map.Map.Name}  (unavailable)";
        }
        var changed = _session!.ChangedCellCount(map.Map.Name);
        return changed > 0 ? $"{map.Map.Name}  ({changed} changed)" : map.Map.Name;
    }

    private void RefreshTreeLabels()
    {
        foreach (TreeViewItem group in MapTree.Items)
        {
            foreach (TreeViewItem item in group.Items)
            {
                var map = _session!.Get((string)item.Tag);
                item.Header = TreeLabel(map);
                item.FontWeight = map.IsAvailable && _session.ChangedCellCount(map.Map.Name) > 0 ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
    }

    private void MapTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is TreeViewItem { Tag: string name })
        {
            ShowMap(name);
        }
    }

    private void ShowMap(string? name)
    {
        _selectedMap = name;
        MapGrid.Columns.Clear();
        MapGrid.ItemsSource = null;
        RevertButton.IsEnabled = false;

        if (_session is null || name is null)
        {
            MapTitle.Text = _session is null ? "Open a stock file to start" : "Pick a map on the left";
            MapDescription.Text = "";
            MapAxes.Text = "";
            return;
        }

        var resolved = _session.Get(name);
        MapTitle.Text = name;
        MapDescription.Text = $"{resolved.Map.Purpose}. Change when: {resolved.Map.ChangeWhen}.";
        if (!resolved.IsAvailable)
        {
            MapAxes.Text = "Can't edit: " + resolved.Problem;
            return;
        }

        var table = resolved.Table!;
        var stock = _session.ReadStock(name);
        var working = _session.ReadWorking(name);
        var x = _session.XAxis(name);
        var y = _session.YAxis(name);
        var transpose = table.Rows == 1 && table.Columns > TransposeAboveColumns;
        var format = "F" + Math.Clamp(table.DecimalPlaces, 0, 6).ToString(CultureInfo.InvariantCulture);

        var xUnits = table.XAxis?.Units ?? "";
        var yUnits = table.YAxis?.Units ?? "";
        MapAxes.Text = table.IsConstant
            ? $"Single value, in {Unit(table.Units)}. Description: {table.Description}"
            : $"Values in {Unit(table.Units)}. Columns: {Unit(transpose ? yUnits : xUnits)}. Rows: {Unit(transpose ? xUnits : yUnits)}. Description: {table.Description}";

        var session = _session;
        MapCell Cell(int r, int c) => new(working[r, c], stock[r, c], v => session.SetValue(name, r, c, v));

        var rows = new List<MapRow>();
        int displayColumns;
        if (transpose)
        {
            displayColumns = 1;
            for (var c = 0; c < table.Columns; c++)
            {
                rows.Add(new MapRow(Axis(x, c), [Cell(0, c)]));
            }
        }
        else
        {
            displayColumns = table.Columns;
            for (var r = 0; r < table.Rows; r++)
            {
                var cells = Enumerable.Range(0, table.Columns).Select(c => Cell(r, c)).ToList();
                rows.Add(new MapRow(table.Rows == 1 ? "" : Axis(y, r), cells));
            }
        }

        foreach (var row in rows)
        {
            foreach (var cell in row.Cells)
            {
                cell.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(MapCell.Value))
                    {
                        OnMapEdited();
                    }
                };
            }
        }

        for (var c = 0; c < displayColumns; c++)
        {
            var header = transpose ? Unit(table.Units) : table.IsConstant ? Unit(table.Units) : Axis(x, c);
            MapGrid.Columns.Add(new DataGridTextColumn
            {
                Header = header,
                Binding = new Binding($"Cells[{c}].Value") { StringFormat = format, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus },
                CellStyle = ChangedCellStyle(c),
                MinWidth = 56,
            });
        }
        MapGrid.ItemsSource = rows;
        RevertButton.IsEnabled = true;
    }

    private Style ChangedCellStyle(int column)
    {
        var style = new Style(typeof(DataGridCell));
        style.Setters.Add(new Setter(ToolTipProperty, new Binding($"Cells[{column}].ToolTip")));
        var trigger = new DataTrigger { Binding = new Binding($"Cells[{column}].IsChanged"), Value = true };
        trigger.Setters.Add(new Setter(BackgroundProperty, FindResource("ChangedCell")));
        trigger.Setters.Add(new Setter(ForegroundProperty, Brushes.Black));
        style.Triggers.Add(trigger);
        return style;
    }

    private void OnMapEdited()
    {
        RefreshTreeLabels();
        RefreshFindings();
    }

    private void Revert_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || _selectedMap is null)
        {
            return;
        }
        _session.RevertToStock(_selectedMap);
        ShowMap(_selectedMap);
        OnMapEdited();
    }

    private void RefreshFindings()
    {
        Findings.Items.Clear();
        if (_session is null)
        {
            SaveButton.IsEnabled = false;
            return;
        }
        _findings = SafetyChecker.Check(_session);
        foreach (var finding in _findings)
        {
            Findings.Items.Add(new TextBlock
            {
                Text = $"{(finding.Severity == Severity.Error ? "BLOCKED" : "Warning")}  {finding.Map}: {finding.Message}",
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)FindResource(finding.Severity == Severity.Error ? "ErrorText" : "WarningText"),
            });
        }
        if (_findings.Count == 0)
        {
            Findings.Items.Add(new TextBlock { Text = _session.Changes().Count == 0 ? "No changes yet." : "No problems found.", Foreground = Brushes.Gray });
        }
        if (_findings.All(f => f.Severity != Severity.Warning))
        {
            AcknowledgeWarnings.IsChecked = false;
        }
        AcknowledgeWarnings.IsEnabled = _findings.Any(f => f.Severity == Severity.Warning);
        UpdateSaveButton();
    }

    private void Acknowledge_Changed(object sender, RoutedEventArgs e) => UpdateSaveButton();

    private void UpdateSaveButton() =>
        SaveButton.IsEnabled = _session is not null
            && _stockChecksumsVerified
            && _session.Changes().Count > 0
            && SafetyChecker.CanSave(_findings, AcknowledgeWarnings.IsChecked == true);

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || Me7Sum() is not { } tool)
        {
            return;
        }
        // Re-run the checks at the moment of saving, in case anything changed since the list was drawn.
        RefreshFindings();
        if (!SafetyChecker.CanSave(_findings, AcknowledgeWarnings.IsChecked == true))
        {
            return;
        }

        var stockName = Path.GetFileNameWithoutExtension(_session.StockPath);
        var dialog = new SaveFileDialog
        {
            Title = "Save tuned file (the stock file is never overwritten)",
            Filter = "ECU image (*.bin)|*.bin",
            InitialDirectory = Path.GetDirectoryName(_session.StockPath),
            FileName = $"{stockName}-tuned-{DateTime.Now:yyyyMMdd-HHmm}.bin",
            OverwritePrompt = false,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        SaveButton.IsEnabled = false;
        ChecksumStatus.Text = "Correcting and verifying checksums...";
        try
        {
            var result = await ChecksumGate.SaveAsync(tool, _session.Working, _session.StockPath, dialog.FileName);
            if (result.Saved)
            {
                _lastSavedPath = result.Path;
                var changes = string.Join("\n", _session.Changes().Select(c => $"  {c.Name}: {c.ChangedCells} cells"));
                MessageBox.Show(this,
                    $"Saved {result.Path}\n\nChecksums corrected and verified by ME7Sum.\n\nChanged maps:\n{changes}\n\nNext: open NefMoto, read and keep a backup of your ECU first, then write this file.",
                    "Tuned file saved", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show(this, result.Message, "Not saved", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, ex.Message, "Not saved", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            UpdateChecksumStatus();
            UpdateSaveButton();
        }
    }

    private void OpenNefMoto_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_settings.NefMotoPath) || !File.Exists(_settings.NefMotoPath))
        {
            MessageBox.Show(this, "Set the NefMoto flasher's location first (toolbar: Set NefMoto location).", "NefMoto not set",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Process.Start(new ProcessStartInfo(_settings.NefMotoPath) { UseShellExecute = true });
        if (_lastSavedPath is not null)
        {
            Clipboard.SetText(_lastSavedPath);
            MessageBox.Show(this,
                $"NefMoto is starting. The tuned file's path is on your clipboard:\n{_lastSavedPath}\n\nIn NefMoto, read and save a full backup first, then write this file.",
                "Flash with NefMoto", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void SetMe7Sum_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Locate ME7Sum.exe", Filter = "ME7Sum|ME7Sum*.exe;me7sum*.exe|Programs (*.exe)|*.exe" };
        if (dialog.ShowDialog(this) == true)
        {
            _settings.Me7SumPath = dialog.FileName;
            _settings.Save();
            UpdateChecksumStatus();
            if (_session is not null && !_stockChecksumsVerified)
            {
                MessageBox.Show(this, "Re-open the stock file so its checksums can be checked.", "ME7Sum set", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
    }

    private void SetNefMoto_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Locate the NefMoto ECU Flasher", Filter = "Programs (*.exe)|*.exe" };
        if (dialog.ShowDialog(this) == true)
        {
            _settings.NefMotoPath = dialog.FileName;
            _settings.Save();
        }
    }

    private Me7SumTool? Me7Sum() =>
        !string.IsNullOrEmpty(_settings.Me7SumPath) && File.Exists(_settings.Me7SumPath) ? new Me7SumTool(_settings.Me7SumPath) : null;

    private void UpdateChecksumStatus()
    {
        ChecksumStatus.Text = Me7Sum() is null
            ? "ME7Sum not set: saving is disabled until you set its location."
            : _session is null
                ? "ME7Sum ready."
                : _stockChecksumsVerified ? "Stock checksums verified." : "Stock checksums not checked yet: re-open the file.";
    }

    private static string Axis(IReadOnlyList<double> axis, int index) =>
        index < axis.Count ? axis[index].ToString("0.##", CultureInfo.CurrentCulture) : index.ToString(CultureInfo.CurrentCulture);

    private static string Unit(string units) => string.IsNullOrWhiteSpace(units) || units == "-" ? "no unit" : units;
}
