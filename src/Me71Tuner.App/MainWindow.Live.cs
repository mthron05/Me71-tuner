using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Me71Tuner.Core.Logging;
using Microsoft.Win32;

namespace Me71Tuner.App;

/// <summary>
/// Live view: runs ME7Logger in the background and, a few times a second, highlights the cells of the open map
/// that the engine is using right now (the nearest cell filled green, the neighbors it interpolates with outlined).
/// Read only: nothing is written to the ECU. Switch maps freely while it runs.
/// </summary>
public partial class MainWindow
{
    private Process? _liveLogger;
    private string? _liveLogPath;
    private string _liveOutput = "";
    private readonly object _liveLock = new();
    private DispatcherTimer? _liveTimer;

    private bool LiveRunning => _liveLogger is { HasExited: false };

    private void Live_Click(object sender, RoutedEventArgs e)
    {
        if (LiveRunning)
        {
            StopLive(quiet: false);
            return;
        }
        StartLive();
    }

    private void StartLive()
    {
        if (_session is null)
        {
            return;
        }
        if (string.IsNullOrEmpty(_settings.Me7LoggerPath) || !File.Exists(_settings.Me7LoggerPath))
        {
            var find = new OpenFileDialog { Title = "Find ME7Logger.exe", Filter = "ME7Logger (ME7Logger.exe)|ME7Logger.exe|Programs (*.exe)|*.exe" };
            if (find.ShowDialog(this) != true)
            {
                return;
            }
            _settings.Me7LoggerPath = find.FileName;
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
        var port = new LogWindow.PortDialog(_settings.LoggerPortArgs ?? "-p COM1") { Owner = this };
        if (port.ShowDialog() != true)
        {
            return;
        }
        _settings.LoggerPortArgs = port.Value;
        _settings.Save();

        var folder = Path.Combine(Path.GetDirectoryName(_session.StockPath)!, "ME7 Workshop logs");
        Directory.CreateDirectory(folder);
        _liveLogPath = Path.Combine(folder, $"live-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        var exe = _settings.Me7LoggerPath!;
        var start = new ProcessStartInfo(exe)
        {
            Arguments = $"{port.Value} -r -o \"{_liveLogPath}\" \"{config}\"",
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        _liveOutput = "";
        try
        {
            _liveLogger = Process.Start(start) ?? throw new InvalidOperationException("ME7Logger didn't start.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, ex.Message, "Can't start ME7Logger", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        _liveLogger.OutputDataReceived += (_, d) => LiveOutput(d.Data);
        _liveLogger.ErrorDataReceived += (_, d) => LiveOutput(d.Data);
        _liveLogger.BeginOutputReadLine();
        _liveLogger.BeginErrorReadLine();
        _liveLogger.EnableRaisingEvents = true;
        _liveLogger.Exited += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (_liveLogger is not null)
            {
                StopLive(quiet: false);
            }
        });
        _liveTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => UpdateLiveCell(), Dispatcher);
        _liveTimer.Start();
        LiveButton.Content = "■ Stop live view";
        LiveMenu.Header = "Stop _live view";
        LiveStatus.Text = "Live: connecting (ignition on)...";
    }

    private void LiveOutput(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }
        lock (_liveLock)
        {
            _liveOutput = (_liveOutput + "\n" + line).Length > 2000 ? line : _liveOutput + "\n" + line;
        }
    }

    private void StopLive(bool quiet)
    {
        _liveTimer?.Stop();
        var process = _liveLogger;
        _liveLogger = null;
        if (process is { HasExited: false })
        {
            try
            {
                process.Kill();
                process.WaitForExit(3000);
            }
            catch (InvalidOperationException)
            {
            }
        }
        process?.Dispose();
        LiveButton.Content = "● Live view";
        LiveMenu.Header = "_Live view: follow the engine on the open map";
        LiveStatus.Text = "";
        ClearLiveCells();
        if (!quiet && _liveLogPath is not null && File.Exists(_liveLogPath))
        {
            LinkedInfo.Text = $"Live view stopped. The session was saved as a log: {_liveLogPath}";
        }
        else if (!quiet && process is not null)
        {
            string output;
            lock (_liveLock)
            {
                output = _liveOutput;
            }
            LinkedInfo.Text = "Live view stopped. ME7Logger: " + string.Join(" ", output.Split('\n').Where(l => l.Length > 0).TakeLast(2));
        }
    }

    private void ClearLiveCells()
    {
        if (MapGrid.ItemsSource is IEnumerable<MapRow> rows)
        {
            foreach (var cell in rows.SelectMany(r => r.Cells))
            {
                cell.Live = 0;
            }
        }
        Graph.SetLive(null);
    }

    /// <summary>Reads the newest sample and marks the cells of the open map the engine is using.</summary>
    private void UpdateLiveCell()
    {
        if (_session is null || _liveLogPath is null || !File.Exists(_liveLogPath))
        {
            string output;
            lock (_liveLock)
            {
                output = _liveOutput;
            }
            var last = output.Split('\n').LastOrDefault(l => l.Length > 0);
            LiveStatus.Text = "Live: " + (last ?? "connecting (ignition on)...");
            return;
        }
        LogFile log;
        try
        {
            log = LogFile.Parse(TailOf(_liveLogPath), "live");
        }
        catch (Exception)
        {
            // A half-written line or a file still being created: try again on the next tick.
            return;
        }
        if (log.Samples.Count == 0)
        {
            LiveStatus.Text = "Live: connected, waiting for samples...";
            return;
        }
        if (_selectedMap is null || CompareViewCombo.SelectedIndex > 0)
        {
            ClearLiveCells();
            LiveStatus.Text = "Live: pick a map to follow.";
            return;
        }
        var point = LiveCell.Locate(_session, _selectedMap, log, out var problem);
        if (point is null)
        {
            ClearLiveCells();
            LiveStatus.Text = $"Live on {_selectedMap}: {problem}";
            return;
        }
        var weights = point.Weights.ToDictionary(w => (w.Row, w.Col), w => w.Weight);
        if (MapGrid.ItemsSource is IEnumerable<MapRow> rows)
        {
            foreach (var cell in rows.SelectMany(r => r.Cells))
            {
                cell.Live = cell.At == (point.Row, point.Col) ? 2 : weights.ContainsKey(cell.At) ? 1 : 0;
            }
        }
        Graph.SetLive(point.Weights);
        string Fmt(double v) => v.ToString("0.#", CultureInfo.CurrentCulture);
        LiveStatus.Text = $"Live on {_selectedMap}: "
            + (point.YValue is { } y ? $"{point.YColumn} {Fmt(y)}  " : "")
            + (point.XValue is { } x ? $"{point.XColumn} {Fmt(x)}  " : "")
            + $"-> map value {point.MapValue.ToString("0.##", CultureInfo.CurrentCulture)}";
    }

    /// <summary>The header and the last lines of the growing live log, read without locking ME7Logger out.</summary>
    private static List<string> TailOf(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (stream.Length <= 65536)
        {
            using var all = new StreamReader(stream, leaveOpen: true);
            var text = all.ReadToEnd();
            var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
            // The last line may still be being written.
            lines.RemoveAt(lines.Count - 1);
            return lines;
        }
        stream.Position = 0;
        var head = new List<string>();
        using (var reader = new StreamReader(stream, leaveOpen: true))
        {
            for (var i = 0; i < 40 && reader.ReadLine() is { } line; i++)
            {
                head.Add(line);
            }
        }
        stream.Seek(-4096, SeekOrigin.End);
        using var tailReader = new StreamReader(stream);
        var tail = tailReader.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        return head.Concat(tail.Skip(1).Take(Math.Max(0, tail.Count - 2))).ToList();
    }
}
