using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Me71Tuner.Core.Logging;
using Me71Tuner.Core.Tuning;
using Microsoft.Win32;

namespace Me71Tuner.App;

/// <summary>One suggested edit as a grid row, with a tick box to pick it.</summary>
public sealed class SuggestionRow(SuggestedEdit edit, string cell)
{
    public bool Apply { get; set; }

    public SuggestedEdit Edit { get; } = edit;

    public string Map => Edit.Map;

    public string Cell { get; } = cell;

    public string Current => Edit.Current.ToString("0.###", CultureInfo.CurrentCulture);

    public string Suggested => Edit.Suggested.ToString("0.###", CultureInfo.CurrentCulture);

    public string Change => Edit.Change.ToString("+0.###;-0.###;0", CultureInfo.CurrentCulture);

    public int Samples => Edit.Samples;

    public string Reason => Edit.Reason;
}

/// <summary>
/// Start ME7Logger, load its logs, see what they show, and pick which suggested edits to write.
/// Nothing is written to the tune until "Apply ticked edits" is pressed.
/// </summary>
public sealed class LogWindow : Window
{
    private const string NoWideband = "(no wideband)";

    private readonly TuneSession _session;
    private readonly AppSettings _settings;
    private readonly Action _afterApply;
    private readonly List<LogFile> _logs = [];
    private readonly ObservableCollection<SuggestionRow> _rows = [];
    private readonly ListBox _logList = new() { Height = 70 };
    private readonly ListBox _findings = new() { Height = 150 };
    private readonly ComboBox _wideband = new() { Width = 180 };
    private readonly TextBox _knock = new() { Width = 50, Text = "1.0" };
    private readonly TextBox _pedal = new() { Width = 50, Text = "90" };
    private readonly TextBox _mafSamples = new() { Width = 50, Text = "20" };
    private readonly TextBlock _status = new() { Margin = new Thickness(0, 4, 0, 0) };
    private readonly DataGrid _grid;

    public LogWindow(TuneSession session, AppSettings settings, Action afterApply)
    {
        _session = session;
        _settings = settings;
        _afterApply = afterApply;
        Title = "Logs and suggested edits";
        Width = 1100;
        Height = 760;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new DockPanel { Margin = new Thickness(10) };

        var tools = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        tools.Children.Add(MakeButton("Prepare logger config...", PrepareConfig_Click,
            "Turn on the variables the analysis needs in an ME7Info template (.cfg)"));
        tools.Children.Add(MakeButton("Start ME7Logger...", StartLogger_Click, "Run ME7Logger in a console window; press Ctrl+C there to stop"));
        tools.Children.Add(MakeButton("Set ME7Logger location...", SetLogger_Click, null));
        tools.Children.Add(new Separator { Width = 12, Visibility = Visibility.Hidden });
        tools.Children.Add(MakeButton("Add logs...", AddLogs_Click, "Load one or more ME7Logger CSV files"));
        tools.Children.Add(MakeButton("Clear logs", (_, _) => { _logs.Clear(); RefreshLogs(); }, null));
        DockPanel.SetDock(tools, Dock.Top);
        root.Children.Add(tools);

        var options = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        options.Children.Add(Label("Wideband lambda column:"));
        options.Children.Add(_wideband);
        options.Children.Add(Label("Knock retard counted from (°):"));
        options.Children.Add(_knock);
        options.Children.Add(Label("Full throttle from pedal (%):"));
        options.Children.Add(_pedal);
        options.Children.Add(Label("Samples per MAF range:"));
        options.Children.Add(_mafSamples);
        options.Children.Add(MakeButton("Analyze", (_, _) => Analyze(), "Read the loaded logs against the open tune"));
        DockPanel.SetDock(options, Dock.Top);
        root.Children.Add(options);

        DockPanel.SetDock(_logList, Dock.Top);
        root.Children.Add(_logList);
        var findingsHeader = new TextBlock { Text = "What the logs show", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 2) };
        DockPanel.SetDock(findingsHeader, Dock.Top);
        root.Children.Add(findingsHeader);
        DockPanel.SetDock(_findings, Dock.Top);
        root.Children.Add(_findings);

        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        bottom.Children.Add(MakeButton("Tick all", (_, _) => SetAll(true), null));
        bottom.Children.Add(MakeButton("Untick all", (_, _) => SetAll(false), null));
        bottom.Children.Add(MakeButton("Apply ticked edits", Apply_Click, "Write the ticked suggestions into the working copy"));
        bottom.Children.Add(new Button { Content = "Close", IsCancel = true, Padding = new Thickness(12, 2, 12, 2), Margin = new Thickness(8, 0, 0, 0) });
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(_status);

        var editsHeader = new TextBlock
        {
            Text = "Suggested edits (worked out from the logs; tick the ones you want, then apply)",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 8, 0, 2),
        };
        DockPanel.SetDock(editsHeader, Dock.Top);
        root.Children.Add(editsHeader);

        _grid = new DataGrid
        {
            ItemsSource = _rows,
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
        };
        _grid.Columns.Add(new DataGridCheckBoxColumn { Header = "Apply", Binding = new Binding(nameof(SuggestionRow.Apply)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged } });
        foreach (var (header, path) in new[]
                 {
                     ("Map", nameof(SuggestionRow.Map)), ("Cell", nameof(SuggestionRow.Cell)), ("Now", nameof(SuggestionRow.Current)),
                     ("Suggested", nameof(SuggestionRow.Suggested)), ("Change", nameof(SuggestionRow.Change)),
                     ("Samples", nameof(SuggestionRow.Samples)), ("Why", nameof(SuggestionRow.Reason)),
                 })
        {
            _grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(path), IsReadOnly = true });
        }
        root.Children.Add(_grid);

        Content = root;
        RefreshLogs();
    }

    private static Button MakeButton(string text, RoutedEventHandler click, string? tip)
    {
        var b = new Button { Content = text, Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 0, 6, 4), ToolTip = tip };
        b.Click += click;
        return b;
    }

    private static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 4) };

    private void AddLogs_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Add logs", Filter = "CSV logs (*.csv)|*.csv|All files (*.*)|*.*", Multiselect = true };
        if (!string.IsNullOrEmpty(_settings.Me7LoggerPath))
        {
            var logs = Path.Combine(Path.GetDirectoryName(_settings.Me7LoggerPath)!, "..", "logs");
            if (Directory.Exists(logs))
            {
                dialog.InitialDirectory = Path.GetFullPath(logs);
            }
        }
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        var problems = new List<string>();
        foreach (var file in dialog.FileNames)
        {
            try
            {
                _logs.Add(LogFile.Load(file));
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                problems.Add(ex.Message);
            }
        }
        RefreshLogs();
        if (problems.Count > 0)
        {
            MessageBox.Show(this, string.Join("\n", problems), "Some logs couldn't be read", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        Analyze();
    }

    private void RefreshLogs()
    {
        _logList.ItemsSource = _logs.Select(l => $"{l.Source}: {l.Samples.Count:N0} samples, {l.Columns.Count} columns").ToList();
        var previous = _wideband.SelectedItem as string;
        var columns = new List<string> { NoWideband };
        columns.AddRange(_logs.SelectMany(l => l.Columns).Distinct(StringComparer.OrdinalIgnoreCase).Where(c => !c.Equals("TimeStamp", StringComparison.OrdinalIgnoreCase)));
        _wideband.ItemsSource = columns;
        _wideband.SelectedItem = previous is not null && columns.Contains(previous) ? previous : NoWideband;
        if (_logs.Count == 0)
        {
            _findings.ItemsSource = null;
            _rows.Clear();
            _status.Text = "Add one or more ME7Logger CSV logs to start.";
        }
    }

    private void Analyze()
    {
        if (_logs.Count == 0)
        {
            return;
        }
        if (!TryRead(_knock, out var knock) || !TryRead(_pedal, out var pedal) || !TryRead(_mafSamples, out var mafSamples))
        {
            _status.Text = "Check the numbers in the options row.";
            return;
        }
        var options = new LogAnalysisOptions
        {
            KnockRetardThreshold = knock,
            WotPedalPercent = pedal,
            MinSamplesPerMafBin = (int)Math.Max(1, mafSamples),
            WidebandColumn = _wideband.SelectedItem is string w && w != NoWideband ? w : null,
        };
        var report = LogAnalyzer.Analyze(_session, _logs, options);
        _findings.ItemsSource = report.Findings.Select(f => $"{(f.Severity == LogSeverity.Warning ? "⚠ " : "")}{f.Topic}: {f.Text}").ToList();
        _rows.Clear();
        foreach (var edit in report.Edits)
        {
            _rows.Add(new SuggestionRow(edit, CellLabel(edit)));
        }
        _status.Text = $"{report.SampleCount:N0} samples read. {report.Edits.Count} suggested cell changes. None are applied until you tick them and press Apply.";
    }

    private string CellLabel(SuggestedEdit edit)
    {
        try
        {
            var x = _session.XAxis(edit.Map);
            var y = _session.YAxis(edit.Map);
            if (edit.Map == "MLHFM")
            {
                var v = x.Count > edit.Col && x.Count > 1 ? x[edit.Col] : y[edit.Row];
                return $"{v:0.000} V";
            }
            return $"{(edit.Row < y.Count ? y[edit.Row] : edit.Row):0} rpm, {(edit.Col < x.Count ? x[edit.Col] : edit.Col):0.#}% load";
        }
        catch (InvalidOperationException)
        {
            return $"row {edit.Row}, col {edit.Col}";
        }
    }

    private void SetAll(bool value)
    {
        foreach (var r in _rows)
        {
            r.Apply = value;
        }
        _grid.Items.Refresh();
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        var picked = _rows.Where(r => r.Apply).ToList();
        if (picked.Count == 0)
        {
            _status.Text = "Nothing ticked.";
            return;
        }
        var maps = picked.Select(r => r.Map).Distinct().ToList();
        if (MessageBox.Show(this, $"Write {picked.Count} cells into {string.Join(", ", maps)}? You can still revert each map to stock before saving.",
                "Apply suggested edits", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }
        var failed = new List<string>();
        foreach (var r in picked)
        {
            try
            {
                _session.SetValue(r.Map, r.Edit.Row, r.Edit.Col, r.Edit.Suggested);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
            {
                failed.Add($"{r.Map} {r.Cell}: {ex.Message}");
            }
        }
        _afterApply();
        _status.Text = $"Applied {picked.Count - failed.Count} cells. Safety checks in the main window have been re-run.";
        if (failed.Count > 0)
        {
            MessageBox.Show(this, string.Join("\n", failed), "Some cells weren't written", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        Analyze();
    }

    private void PrepareConfig_Click(object sender, RoutedEventArgs e)
    {
        var open = new OpenFileDialog
        {
            Title = "Pick the log template ME7Info made for your file (ME7Info -t yourfile.bin)",
            Filter = "ME7Logger config (*.cfg)|*.cfg|All files (*.*)|*.*",
        };
        if (open.ShowDialog(this) != true)
        {
            return;
        }
        var result = LoggerConfig.EnableVariables(File.ReadAllLines(open.FileName), LogAnalyzer.WantedVariables, samplesPerSecond: 20);
        var save = new SaveFileDialog
        {
            Title = "Save logger config",
            Filter = "ME7Logger config (*.cfg)|*.cfg",
            InitialDirectory = Path.GetDirectoryName(open.FileName),
            FileName = "me71tuner_log.cfg",
        };
        if (save.ShowDialog(this) != true)
        {
            return;
        }
        if (string.Equals(Path.GetFullPath(save.FileName), Path.GetFullPath(open.FileName), StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "Save it under a new name so the template stays as it was.", "Logger config", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        File.WriteAllLines(save.FileName, result.Lines);
        _settings.LoggerConfigPath = save.FileName;
        _settings.Save();
        MessageBox.Show(this,
            $"Saved {save.FileName}\n\nTurned on: {(result.Enabled.Count > 0 ? string.Join(", ", result.Enabled) : "nothing new")}\n" +
            (result.NotInTemplate.Count > 0 ? $"Not in the template (not logged): {string.Join(", ", result.NotInTemplate)}\n" : "") +
            "\nSample rate set to 20 per second. Check the port and speed settings in the file match your cable.",
            "Logger config saved", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void SetLogger_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Find ME7Logger.exe", Filter = "ME7Logger (ME7Logger.exe)|ME7Logger.exe|Programs (*.exe)|*.exe" };
        if (dialog.ShowDialog(this) == true)
        {
            _settings.Me7LoggerPath = dialog.FileName;
            _settings.Save();
        }
    }

    private void StartLogger_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_settings.Me7LoggerPath) || !File.Exists(_settings.Me7LoggerPath))
        {
            SetLogger_Click(sender, e);
            if (string.IsNullOrEmpty(_settings.Me7LoggerPath) || !File.Exists(_settings.Me7LoggerPath))
            {
                return;
            }
        }
        var config = _settings.LoggerConfigPath;
        if (string.IsNullOrEmpty(config) || !File.Exists(config))
        {
            var pick = new OpenFileDialog { Title = "Pick the logger config (.cfg)", Filter = "ME7Logger config (*.cfg)|*.cfg" };
            if (pick.ShowDialog(this) != true)
            {
                return;
            }
            config = pick.FileName;
            _settings.LoggerConfigPath = config;
        }
        var args = new PortDialog(_settings.LoggerPortArgs ?? "-p COM1") { Owner = this };
        if (args.ShowDialog() != true)
        {
            return;
        }
        _settings.LoggerPortArgs = args.Value;
        _settings.Save();

        var exe = _settings.Me7LoggerPath;
        var start = new ProcessStartInfo("cmd.exe", $"/k \"\"{exe}\" {args.Value} \"{config}\"\"")
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        Process.Start(start);
        _status.Text = "ME7Logger is running in its own window. Ignition on, engine off to connect; press Ctrl+C there to stop. Then add the new CSV from its logs folder.";
    }

    private static bool TryRead(TextBox box, out double value) =>
        double.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
        || double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    /// <summary>Asks for the port arguments ME7Logger should use (for example "-p COM3", or "-f" for an FTDI cable).</summary>
    private sealed class PortDialog : Window
    {
        private readonly TextBox _box;

        public PortDialog(string current)
        {
            Title = "ME7Logger connection";
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var panel = new StackPanel { Margin = new Thickness(16), MaxWidth = 420 };
            panel.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = "Connection options passed to ME7Logger: \"-p COM3\" for a cable on COM3, or \"-f\" to use an FTDI cable directly.",
            });
            _box = new TextBox { Text = current, Margin = new Thickness(0, 8, 0, 0) };
            panel.Children.Add(_box);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var ok = new Button { Content = "Start", IsDefault = true, Padding = new Thickness(12, 2, 12, 2) };
            ok.Click += (_, _) => DialogResult = true;
            buttons.Children.Add(ok);
            buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(12, 2, 12, 2), Margin = new Thickness(8, 0, 0, 0) });
            panel.Children.Add(buttons);
            Content = panel;
        }

        public string Value => _box.Text.Trim();
    }
}
