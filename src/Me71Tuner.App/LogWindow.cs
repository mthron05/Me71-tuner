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
    private readonly ListBox _pulls = new() { Width = 300 };
    private readonly PullChart _chart = new() { MinHeight = 260 };
    private readonly DataGrid _bands = ReadOnlyGrid();
    private readonly DataGrid _holding = ReadOnlyGrid();
    private BoostReport? _boost;
    private readonly Button _loggerButton;
    private readonly TextBlock _live = new() { FontFamily = new System.Windows.Media.FontFamily("Consolas"), Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap };
    private Process? _logger;
    private string? _liveLogPath;
    private readonly System.Windows.Threading.DispatcherTimer _liveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private string _loggerOutput = "";

    /// <summary>Paths of the logs loaded from files, for the project file.</summary>
    public IReadOnlyList<string> LogPaths => _logs.Select(l => l.FilePath).OfType<string>().ToList();

    public LogWindow(TuneSession session, AppSettings settings, Action afterApply, IEnumerable<string>? reopenLogs = null)
    {
        _session = session;
        _settings = settings;
        _afterApply = afterApply;
        Title = "Logs and suggested edits";
        Width = 1100;
        Height = 820;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new DockPanel { Margin = new Thickness(10) };

        var tools = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        tools.Children.Add(MakeButton("Prepare logger config...", PrepareConfig_Click,
            "Turn on the variables the analysis needs in an ME7Info template (.cfg)"));
        _loggerButton = MakeButton("Start logging", StartLogger_Click, "Run ME7Logger inside the app; the log loads here when you stop");
        tools.Children.Add(_loggerButton);
        tools.Children.Add(MakeButton("Set ME7Logger location...", SetLogger_Click, null));
        tools.Children.Add(new Separator { Width = 12, Visibility = Visibility.Hidden });
        tools.Children.Add(MakeButton("Add logs...", AddLogs_Click, "Load one or more ME7Logger CSV files"));
        tools.Children.Add(MakeButton("Clear logs", (_, _) => { _logs.Clear(); RefreshLogs(); }, null));
        tools.Children.Add(MakeButton("PID helper...", (_, _) =>
        {
            new PidHelperWindow(_session, _boost, _afterApply) { Owner = this }.ShowDialog();
        }, "Scratch copy of a boost map: fill it from rpm points or the duty these logs show, then write it"));
        tools.Children.Add(MakeButton("Open in ECUxPlot", OpenEcuxPlot_Click, "Open the selected log (or all loaded logs) in ECUxPlot"));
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

        DockPanel.SetDock(_live, Dock.Top);
        root.Children.Add(_live);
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
        var editsPanel = new DockPanel();
        var editsHeader = new TextBlock
        {
            Text = "Worked out from the logs. Tick the ones you want, then apply.",
            Margin = new Thickness(0, 4, 0, 4),
        };
        DockPanel.SetDock(editsHeader, Dock.Top);
        editsPanel.Children.Add(editsHeader);
        editsPanel.Children.Add(_grid);

        var pullsPanel = new DockPanel();
        DockPanel.SetDock(_pulls, Dock.Left);
        pullsPanel.Children.Add(_pulls);
        pullsPanel.Children.Add(new Border { Child = _chart, Margin = new Thickness(6, 0, 0, 0), BorderBrush = (System.Windows.Media.Brush)Application.Current.FindResource("BorderBrush"), BorderThickness = new Thickness(1) });
        _pulls.SelectionChanged += (_, _) => ShowPull();

        var holdingPanel = new DockPanel();
        var holdingNote = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 4),
            Text = "Average N75 duty (ldtvm) while boost was within 50 hPa of the request at full throttle, by rpm and requested boost above ambient. " +
                   "KFLDIMX (I-term limit) and KFLDRL are laid out by rpm and boost too, so this is the duty your turbos actually needed. The app doesn't write it anywhere.",
        };
        DockPanel.SetDock(holdingNote, Dock.Top);
        holdingPanel.Children.Add(holdingNote);
        holdingPanel.Children.Add(_holding);

        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = "Suggested edits", Content = editsPanel });
        tabs.Items.Add(new TabItem { Header = "Boost pulls (chart)", Content = pullsPanel });
        tabs.Items.Add(new TabItem { Header = "Boost PID by rpm", Content = _bands });
        tabs.Items.Add(new TabItem { Header = "Duty that held boost", Content = holdingPanel });
        root.Children.Add(tabs);

        Content = root;
        _liveTimer.Tick += (_, _) => UpdateLive();
        Closing += (_, e) =>
        {
            if (_logger is { HasExited: false }
                && MessageBox.Show(this, "Logging is running. Stop it and close?", "Logs", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            StopLogger(loadLog: false);
        };
        foreach (var path in reopenLogs ?? [])
        {
            try
            {
                if (File.Exists(path))
                {
                    _logs.Add(LogFile.Load(path));
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                // A project log that can't be read any more is just left out.
            }
        }
        RefreshLogs();
        if (_logs.Count > 0)
        {
            Loaded += (_, _) => Analyze();
        }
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
            _boost = null;
            _pulls.ItemsSource = null;
            _bands.ItemsSource = null;
            _holding.ItemsSource = null;
            _chart.Show([], [], "", "");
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
        _boost = report.Boost;
        _pulls.ItemsSource = _boost?.Pulls.Select(p => p.Label).ToList();
        _bands.ItemsSource = _boost?.Bands.Select(b => new
        {
            Rpm = b.Rpm,
            Samples = b.Samples,
            ErrorHpa = Round(b.ErrorHpa, 0),
            N75Duty = Round(b.DutyPercent, 1),
            P = Round(b.PTerm, 2),
            I = Round(b.ITerm, 2),
            D = Round(b.DTerm, 2),
            ILimit = Round(b.ITermLimit, 2),
        }).ToList();
        _holding.ItemsSource = _boost?.HoldingDuty.Select(c => new
        {
            Rpm = c.Rpm,
            BoostAboveAmbientHpa = c.BoostHpa,
            N75Duty = Round(c.DutyPercent, 1),
            Samples = c.Samples,
        }).ToList();
        _chart.Show([], [], "", "");
        _status.Text = $"{report.SampleCount:N0} samples read. {report.Edits.Count} suggested cell changes. None are applied until you tick them and press Apply.";
    }

    private static DataGrid ReadOnlyGrid() => new()
    {
        AutoGenerateColumns = true,
        IsReadOnly = true,
        CanUserAddRows = false,
        HeadersVisibility = DataGridHeadersVisibility.Column,
    };

    private static string Round(double? value, int digits) =>
        value is { } v && !double.IsNaN(v) ? Math.Round(v, digits).ToString(CultureInfo.CurrentCulture) : "";

    private void ShowPull()
    {
        if (_boost is null || _pulls.SelectedIndex < 0 || _pulls.SelectedIndex >= _boost.Pulls.Count)
        {
            return;
        }
        var pull = _boost.Pulls[_pulls.SelectedIndex];
        var log = _logs.FirstOrDefault(l => l.Source == pull.Log);
        if (log is null)
        {
            return;
        }
        var first = Math.Max(0, pull.FirstSample - 10);
        var last = Math.Min(log.Samples.Count - 1, pull.LastSample + 10);
        var timeCol = log.IndexOfAny("TimeStamp", "time");
        var time = Enumerable.Range(first, last - first + 1)
            .Select(k => timeCol >= 0 && !double.IsNaN(log.Samples[k][timeCol]) ? log.Samples[k][timeCol] : k * 0.05).ToList();
        List<double> Values(params string[] names)
        {
            var c = log.IndexOfAny(names);
            return Enumerable.Range(first, last - first + 1).Select(k => c >= 0 ? log.Samples[k][c] : double.NaN).ToList();
        }
        var series = new List<ChartSeries>
        {
            new("Requested boost", System.Windows.Media.Colors.Gray, Values("pssol_w", "pssol", "BoostPressureDesired"), false),
            new("Actual boost", System.Windows.Media.Colors.WhiteSmoke, Values("pvdks_w", "pvdks", "BoostPressureActual"), false),
            new("N75 duty", System.Windows.Media.Colors.OrangeRed, Values("ldtvm", "ldtvm_w", "WastegateDutyCycle"), true),
            new("Duty before KFLDRL", System.Windows.Media.Colors.LightSalmon, Values("ldtvr_w", "WastegateDutyCycleBeforeLin"), true),
            new("P", System.Windows.Media.Colors.DeepSkyBlue, Values("ldptv", "ldptv_w", "BoostPID-P-Result"), true),
            new("I", System.Windows.Media.Colors.MediumSeaGreen, Values("lditv_w", "lditv", "BoostPID-I-Result"), true),
            new("D", System.Windows.Media.Colors.MediumPurple, Values("ldrdtv", "ldrdtv_w", "BoostPID-D-Result"), true),
            new("I limit", System.Windows.Media.Colors.Goldenrod, Values("ldimx_w", "ldimx", "BoostPID-I-Max", "ldimxr"), true),
        };
        _chart.Show(time, series.Where(s => s.Values.Any(v => !double.IsNaN(v))).ToList(), "hPa", "%");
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

    private void OpenEcuxPlot_Click(object sender, RoutedEventArgs e)
    {
        List<LogFile> chosen = _logList.SelectedIndex >= 0 && _logList.SelectedIndex < _logs.Count ? [_logs[_logList.SelectedIndex]] : _logs;
        var files = chosen.Select(l => l.FilePath).OfType<string>().Where(File.Exists).Distinct().ToList();
        if (files.Count == 0)
        {
            MessageBox.Show(this, "Load a log first (Add logs, or Start logging).", "ECUxPlot", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var exe = _settings.EcuxPlotPath;
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
        {
            exe = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
                .Select(f => Path.Combine(Environment.GetFolderPath(f), "ECUxPlot", "ECUxPlot.exe"))
                .FirstOrDefault(File.Exists);
        }
        if (exe is null)
        {
            var dialog = new OpenFileDialog { Title = "Find ECUxPlot.exe", Filter = "ECUxPlot (ECUxPlot.exe)|ECUxPlot.exe|Programs (*.exe)|*.exe" };
            if (dialog.ShowDialog(this) != true)
            {
                return;
            }
            exe = dialog.FileName;
        }
        _settings.EcuxPlotPath = exe;
        _settings.Save();
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        foreach (var f in files)
        {
            start.ArgumentList.Add(f);
        }
        try
        {
            Process.Start(start);
            _status.Text = $"Opened {files.Count} log(s) in ECUxPlot.";
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Can't start ECUxPlot", MessageBoxButton.OK, MessageBoxImage.Error);
        }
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
        if (_logger is { HasExited: false })
        {
            StopLogger(loadLog: true);
            return;
        }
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

        // Logs go next to the stock file, written as they arrive (-r) so they can be shown live and survive a stop.
        var folder = Path.Combine(Path.GetDirectoryName(_session.StockPath)!, "ME7 Workshop logs");
        Directory.CreateDirectory(folder);
        _liveLogPath = Path.Combine(folder, $"log-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        var exe = _settings.Me7LoggerPath;
        var start = new ProcessStartInfo(exe)
        {
            Arguments = $"{args.Value} -r -o \"{_liveLogPath}\" \"{config}\"",
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        _loggerOutput = "";
        try
        {
            _logger = Process.Start(start) ?? throw new InvalidOperationException("ME7Logger didn't start.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, ex.Message, "Can't start ME7Logger", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        _logger.OutputDataReceived += (_, d) => AppendOutput(d.Data);
        _logger.ErrorDataReceived += (_, d) => AppendOutput(d.Data);
        _logger.BeginOutputReadLine();
        _logger.BeginErrorReadLine();
        _logger.EnableRaisingEvents = true;
        _logger.Exited += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (_logger is not null)
            {
                StopLogger(loadLog: true);
            }
        });
        _loggerButton.Content = "Stop logging";
        _liveTimer.Start();
        _status.Text = "ME7Logger is connecting. Ignition on (engine off) to connect, then start the car and drive. Press Stop logging when done.";
    }

    private void AppendOutput(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }
        lock (_live)
        {
            _loggerOutput = (_loggerOutput + "\n" + line).Length > 2000 ? line : _loggerOutput + "\n" + line;
        }
    }

    private void StopLogger(bool loadLog)
    {
        _liveTimer.Stop();
        var process = _logger;
        _logger = null;
        _loggerButton.Content = "Start logging";
        if (process is { HasExited: false })
        {
            try
            {
                // ME7Logger stops on Ctrl+C in a console; with no console, ending it is the way out. -r means every
                // sample is already on disk.
                process.Kill();
                process.WaitForExit(3000);
            }
            catch (InvalidOperationException)
            {
            }
        }
        process?.Dispose();
        UpdateLive();
        if (!loadLog || _liveLogPath is null || !File.Exists(_liveLogPath))
        {
            if (loadLog)
            {
                _status.Text = "ME7Logger stopped without writing a log. Its messages are shown above.";
            }
            return;
        }
        try
        {
            var log = LogFile.Load(_liveLogPath);
            _logs.Add(log);
            RefreshLogs();
            Analyze();
            _status.Text = $"Logging stopped. {log.Samples.Count:N0} samples loaded from {_liveLogPath}.";
        }
        catch (InvalidDataException ex)
        {
            _status.Text = "Logging stopped, but the log couldn't be read: " + ex.Message;
        }
    }

    /// <summary>Shows the newest sample of the most useful columns while logging.</summary>
    private void UpdateLive()
    {
        string output;
        lock (_live)
        {
            output = _loggerOutput;
        }
        var lastLines = string.Join(" ", output.Split('\n').Where(l => l.Length > 0).TakeLast(2));
        if (_liveLogPath is null || !File.Exists(_liveLogPath))
        {
            _live.Text = _logger is null ? "" : "ME7Logger: " + lastLines;
            return;
        }
        try
        {
            var lines = ReadHeadAndTail(_liveLogPath);
            var log = LogFile.Parse(lines);
            if (log.Samples.Count == 0)
            {
                _live.Text = "ME7Logger: " + lastLines;
                return;
            }
            var last = log.Samples[^1];
            string Show(string label, string format, params string[] names)
            {
                var c = log.IndexOfAny(names);
                return c >= 0 && !double.IsNaN(last[c]) ? $"{label} {last[c].ToString(format, CultureInfo.CurrentCulture)}   " : "";
            }
            var knock = log.IndexesStartingWith("wkr_x").Select(c => Math.Abs(last[c])).Where(v => !double.IsNaN(v)).DefaultIfEmpty(double.NaN).Max();
            _live.Text = (_logger is null ? "Last sample: " : $"Logging ({log.Samples.Count:N0} samples): ")
                + Show("rpm", "0", "nmot_w", "nmot", "EngineSpeed")
                + Show("load %", "0", "rl_w", "EngineLoad")
                + Show("boost hPa", "0", "pvdks_w", "BoostPressureActual")
                + Show("req", "0", "pssol_w", "BoostPressureDesired")
                + Show("N75 %", "0", "ldtvm", "WastegateDutyCycle")
                + (double.IsNaN(knock) ? "" : $"knock {knock:0.0}°   ")
                + Show("lambda", "0.00", "lamsoni_w", "LambdaActual")
                + Show("IAT °C", "0", "tans", "IntakeAirTemperature");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            _live.Text = "ME7Logger: " + lastLines;
        }
    }

    /// <summary>The header lines and the last few lines of a growing log, so the live view stays quick.</summary>
    private static List<string> ReadHeadAndTail(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (stream.Length < 256 * 1024)
        {
            stream.Close();
            return ReadShared(path);
        }
        var head = new List<string>();
        using (var reader = new StreamReader(stream, leaveOpen: true))
        {
            for (var i = 0; i < 40 && reader.ReadLine() is { } line; i++)
            {
                head.Add(line);
            }
        }
        stream.Seek(-8192, SeekOrigin.End);
        using var tailReader = new StreamReader(stream);
        var tail = tailReader.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        // Drop the first (likely partial) line and the last line if it isn't finished yet.
        return head.Concat(tail.Skip(1).Take(Math.Max(0, tail.Count - 2))).ToList();
    }

    /// <summary>Reads a file ME7Logger may still be writing.</summary>
    private static List<string> ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            lines.Add(line);
        }
        return lines;
    }

    private static bool TryRead(TextBox box, out double value) =>
        double.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
        || double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    /// <summary>Asks for the port arguments ME7Logger should use (for example "-p COM3", or "-f" for an FTDI cable).</summary>
    internal sealed class PortDialog : Window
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
