using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Me71Tuner.Core.Checksums;
using Me71Tuner.Core.Flashing;
using Me71Tuner.Core.Rom;
using Microsoft.Win32;

namespace Me71Tuner.App;

/// <summary>
/// Reads and writes the ECU through NefMoto's ecuflash, which ships next to this app in the "flasher" folder.
/// Any 1 MB file can be written; a backup read is offered but not required.
/// </summary>
public sealed class FlashWindow : Window
{
    private readonly AppSettings _settings;
    private readonly Func<IChecksumTool?> _me7Sum;
    private readonly CheckBox _slow = new() { Content = "Slow init (try this if connecting fails)", Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _usb = new() { Width = 40, Text = "", ToolTip = "Cable number from \"List cables\"; blank = first free cable" };
    private readonly TextBox _file = new() { MinWidth = 420, IsReadOnly = true };
    private readonly CheckBox _diff = new() { Content = "Only write sectors that changed (faster)", IsChecked = true, Margin = new Thickness(0, 6, 0, 0) };
    private readonly ProgressBar _progress = new() { Height = 18, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBox _log = new()
    {
        IsReadOnly = true,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        TextWrapping = TextWrapping.Wrap,
        FontFamily = new System.Windows.Media.FontFamily("Consolas"),
    };
    private readonly List<Button> _actions = [];
    private bool _busy;
    private bool _writing;

    public FlashWindow(AppSettings settings, string? fileToWrite, Func<IChecksumTool?> me7Sum)
    {
        _settings = settings;
        _me7Sum = me7Sum;
        Title = "Flash ECU (NefMoto ecuflash)";
        Width = 860;
        Height = 640;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _file.Text = fileToWrite ?? "";

        var root = new DockPanel { Margin = new Thickness(12) };

        var top = new StackPanel();
        top.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
            Text = "Before writing: battery charger on, ignition on, engine off, and nothing else using the cable. Don't turn the ignition off or unplug anything until it says it's done.",
        });

        var connection = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        connection.Children.Add(_slow);
        connection.Children.Add(new TextBlock { Text = "Cable #:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
        connection.Children.Add(_usb);
        connection.Children.Add(Action("List cables", (_, _) => Run("List cables", EcuFlash.UsbListArgs(), false)));
        connection.Children.Add(Action("Read ECU info", (_, _) => Run("Read ECU info", EcuFlash.InfoArgs(Connection()), false)));
        connection.Children.Add(Action("Read fault codes", (_, _) => Run("Read fault codes", EcuFlash.ReadDtcArgs(Connection()), false)));
        connection.Children.Add(Action("Clear fault codes", (_, _) => Run("Clear fault codes", EcuFlash.ClearDtcArgs(Connection()), false)));
        connection.Children.Add(Action("Read ECU to file (backup)...", ReadFull_Click));
        top.Children.Add(connection);

        var fileRow = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        fileRow.Children.Add(new TextBlock { Text = "File to write:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        fileRow.Children.Add(_file);
        fileRow.Children.Add(Action("Choose...", ChooseFile_Click));
        top.Children.Add(fileRow);
        top.Children.Add(_diff);
        var writeButton = Action("Write file to ECU", Write_Click);
        writeButton.FontWeight = FontWeights.SemiBold;
        writeButton.HorizontalAlignment = HorizontalAlignment.Left;
        writeButton.Margin = new Thickness(0, 8, 0, 0);
        top.Children.Add(writeButton);
        top.Children.Add(_progress);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        var note = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
            Margin = new Thickness(0, 6, 0, 0),
            Text = $"Flashing uses NefMoto's open-source ecuflash (GPL-3.0, github.com/NefMoto/NefMotoOpenSource, commit {EcuFlash.SourceCommit[..7]}), run as a separate program.",
        };
        DockPanel.SetDock(note, Dock.Bottom);
        root.Children.Add(note);
        root.Children.Add(new Border { Child = _log, Margin = new Thickness(0, 8, 0, 0), BorderBrush = (System.Windows.Media.Brush)Application.Current.FindResource("BorderBrush"), BorderThickness = new Thickness(1) });
        Content = root;

        Closing += (_, e) =>
        {
            if (_writing)
            {
                MessageBox.Show(this, "A write is running. Closing now could leave the ECU half-written. Wait until it finishes.", "Flash ECU",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                e.Cancel = true;
            }
        };

        if (FindEcuflash() is null)
        {
            Append("ecuflash.exe wasn't found next to the app (flasher\\ecuflash.exe). Download the full app zip, or set its location from the main window.");
        }
    }

    private Button Action(string text, RoutedEventHandler click)
    {
        var b = new Button { Content = text, Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(6, 0, 0, 4) };
        b.Click += click;
        _actions.Add(b);
        return b;
    }

    private FlashConnection Connection() => new(
        _slow.IsChecked == true,
        int.TryParse(_usb.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var usb) ? usb : null);

    private string? FindEcuflash()
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "flasher", "ecuflash.exe");
        if (File.Exists(bundled))
        {
            return bundled;
        }
        return !string.IsNullOrEmpty(_settings.EcuflashPath) && File.Exists(_settings.EcuflashPath) ? _settings.EcuflashPath : null;
    }

    private void ChooseFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "File to write to the ECU", Filter = "ECU image (*.bin)|*.bin|All files (*.*)|*.*" };
        if (!string.IsNullOrEmpty(_file.Text) && Directory.Exists(Path.GetDirectoryName(_file.Text)))
        {
            dialog.InitialDirectory = Path.GetDirectoryName(_file.Text);
        }
        if (dialog.ShowDialog(this) == true)
        {
            _file.Text = dialog.FileName;
        }
    }

    private void ReadFull_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save the ECU read as",
            Filter = "ECU image (*.bin)|*.bin",
            FileName = $"ecu-read-{DateTime.Now:yyyyMMdd-HHmm}.bin",
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(this) == true)
        {
            Run("Read ECU to file", EcuFlash.ReadFullArgs(Connection(), dialog.FileName), false);
        }
    }

    private async void Write_Click(object sender, RoutedEventArgs e)
    {
        var path = _file.Text;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            MessageBox.Show(this, "Choose the file to write first.", "Flash ECU", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Checks on the file itself. They warn; the decision is yours.
        var warnings = new List<string>();
        var length = new FileInfo(path).Length;
        if (length != RomImage.Me71FlashSize)
        {
            MessageBox.Show(this, $"The file is {length:N0} bytes. A full ME7.1 image is 1,048,576 bytes, so it can't be written with the 29F800BB layout.",
                "Flash ECU", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        var id = RomImage.Load(path).FindIdentification();
        if (id is null || !id.StartsWith("8D0907551M", StringComparison.Ordinal))
        {
            warnings.Add($"The file doesn't identify as an 8D0907551M (found: {id ?? "no ID"}).");
        }
        if (_me7Sum() is { } tool)
        {
            Append("Checking the file's checksums with ME7Sum...");
            try
            {
                var check = await ChecksumGate.VerifyStockAsync(tool, path);
                Append(check.Ok ? "Checksums OK." : $"ME7Sum found {check.ErrorsFound} checksum error(s).");
                if (!check.Ok)
                {
                    warnings.Add($"ME7Sum found {check.ErrorsFound} checksum error(s). An ECU with bad checksums won't start the car.");
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                warnings.Add("ME7Sum couldn't check the file (" + ex.Message + "), so its checksums weren't checked.");
            }
        }
        else
        {
            warnings.Add("ME7Sum isn't set up, so the file's checksums weren't checked.");
        }

        // Like NefMoto: connect and read the ECU's identification first, and only offer the write if that works.
        var info = await RunAsync("Read ECU info (check before writing)", EcuFlash.InfoArgs(Connection()), false);
        if (info is not { Succeeded: true })
        {
            MessageBox.Show(this, "Couldn't connect to the ECU and read its identification, so nothing was written. Check the cable, ignition on, and try Slow init.",
                "Write to ECU", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        var ecuPart = EcuFlash.FindPartNumber(info.Output);
        var filePart = id is null ? null : EcuFlash.FindPartNumber(id);
        if (ecuPart is null)
        {
            warnings.Add("The ECU answered, but its part number wasn't found in what it sent back. Check the info in the log.");
        }
        else if (filePart is not null && !string.Equals(ecuPart, filePart, StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add($"The ECU is a {ecuPart} but the file is for {filePart}.");
        }
        var ecuVersion = EcuFlash.FindSoftwareVersion(info.Output, ecuPart);
        var fileVersion = id is null ? null : EcuFlash.FindSoftwareVersion(id, filePart);
        if (ecuVersion is not null && fileVersion is not null && ecuVersion != fileVersion)
        {
            warnings.Add($"The ECU runs software {ecuVersion} but the file is {fileVersion}. Writing a different version is a full software change, not just a tune.");
        }

        var text = $"Connected to: {ecuPart ?? "unknown part"}{(ecuVersion is null ? "" : " " + ecuVersion)}\n\nWrite {Path.GetFileName(path)} to the ECU ({(_diff.IsChecked == true ? "changed sectors only" : "whole flash")})?\n\n" +
                   (warnings.Count > 0 ? "Warnings:\n  - " + string.Join("\n  - ", warnings) + "\n\n" : "") +
                   "Charger on, ignition on, engine off. Don't interrupt it once it starts.";
        if (MessageBox.Show(this, text, "Write to ECU", MessageBoxButton.YesNo, warnings.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }
        Run("Write file to ECU", EcuFlash.WriteArgs(Connection(), path, _diff.IsChecked == true), true);
    }

    private async void Run(string what, IReadOnlyList<string> args, bool isWrite) => await RunAsync(what, args, isWrite);

    private async Task<FlashResult?> RunAsync(string what, IReadOnlyList<string> args, bool isWrite)
    {
        FlashResult? result = null;
        if (_busy)
        {
            return null;
        }
        if (FindEcuflash() is not { } exe)
        {
            MessageBox.Show(this, "ecuflash.exe wasn't found. It ships in the app's \"flasher\" folder.", "Flash ECU", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
        _busy = true;
        _writing = isWrite;
        _actions.ForEach(b => b.IsEnabled = false);
        _progress.Value = 0;
        Append($"--- {what} ({DateTime.Now:T}) ---");
        try
        {
            result = await EcuFlash.RunAsync(exe, args, line => Dispatcher.BeginInvoke(() => OnLine(line)));
            Append(result.Succeeded ? $"--- {what}: done ---" : $"--- {what} FAILED (exit code {result.ExitCode}) ---");
            if (what.StartsWith("Read ECU info", StringComparison.Ordinal) && EcuFlash.FindPartNumber(result.Output) is { } part)
            {
                Append(part.StartsWith("8D0907551M", StringComparison.Ordinal) ? $"ECU part number {part}." : $"Note: ECU reports {part}, not 8D0907551M.");
            }
            if (isWrite)
            {
                MessageBox.Show(this,
                    result.Succeeded
                        ? "Write finished and verified. Turn the ignition off for at least 10 seconds, then on, before starting the car."
                        : "The write didn't finish. Don't turn the ignition off. Try the write again (whole flash). If it still fails, NefMoto's boot-mode recovery can bring the ECU back.",
                    "Write to ECU", MessageBoxButton.OK, result.Succeeded ? MessageBoxImage.Information : MessageBoxImage.Error);
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Append("Couldn't run ecuflash: " + ex.Message);
        }
        finally
        {
            _busy = false;
            _writing = false;
            _actions.ForEach(b => b.IsEnabled = true);
        }
        return result;
    }

    private void OnLine(string line)
    {
        if (EcuFlash.ParsePercent(line) is { } percent)
        {
            _progress.Value = percent;
            return;
        }
        Append(line);
    }

    private void Append(string line)
    {
        _log.AppendText(line + Environment.NewLine);
        _log.ScrollToEnd();
    }
}
