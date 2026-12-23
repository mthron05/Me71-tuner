using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Me71Tuner.Core.Checksums;
using Me71Tuner.Core.Tuning;
using Me71Tuner.Core.Xdf;
using Microsoft.Win32;

namespace Me71Tuner.App;

/// <summary>
/// Base file builder: open a file and its XDF, add patches and hardware setup, save with corrected checksums.
/// Map tuning itself is done in TunerPro.
/// </summary>
public partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettings.Load();
    private TuneSession? _session;
    private bool _stockChecksumsVerified;
    private IReadOnlyList<SafetyFinding> _findings = [];
    private bool _syncingCombos;
    private CarSetup? _carSetup;

    public MainWindow()
    {
        InitializeComponent();
        UpdateChecksumStatus();
        RefreshChanges();
    }

    /// <summary>For the CI smoke test: null when the main layout has real room, otherwise what is wrong.</summary>
    public string? LayoutProblem =>
        SetupColumn.ActualHeight < 200 ? $"Setup column is only {SetupColumn.ActualHeight:0} px tall."
        : ChangesList.ActualHeight < 100 ? $"Changes list is only {ChangesList.ActualHeight:0} px tall."
        : SaveButton.ActualWidth < 20 ? "Save button is not shown."
        : null;

    private async void StartOver_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }
        if (HasChanges() && MessageBox.Show(this, "Drop every change made since you opened this file?", "Start over",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }
        if (await OpenFilesAsync(_openedBin!, _openedXdf!))
        {
            LastAction.Text = "Started over from the file you opened.";
        }
    }

    private string? _openedBin;
    private string? _openedXdf;

    private bool HasChanges() =>
        _session is not null && (_session.Changes().Count > 0 || _session.PatchesAddedThisSession || _session.ChangedAxes().Count > 0);

    private void UpdateToolButtons()
    {
        var session = _session;
        var open = session is not null;
        ThrottleButton.IsEnabled = session is not null && ThrottleRescaler.Maps.All(m => session.Get(m).IsAvailable);
        LaunchButton.IsEnabled = open;
        InjectorButton.IsEnabled = session?.Get("KRKTE").IsAvailable == true;
        MafButton.IsEnabled = session is not null && MafScaling.Problem(session) is null;
        CarSetupButton.IsEnabled = open;
        AxisBulkButton.IsEnabled = open;
        StartOverButton.IsEnabled = open;
        LaunchButton.Content = session?.AlNlsAddedThisSession == true ? "Remove 2-step / no-lift shift" : "Install 2-step / no-lift shift...";
        SyncPatchCombos();
        SyncDeletes();
        SyncSwitches();
    }

    private void AfterPatchChange()
    {
        RefreshFindings();
        UpdateToolButtons();
        RefreshChanges();
    }

    /// <summary>Lists every map, axis and patch that differs from the file that was opened.</summary>
    private void RefreshChanges()
    {
        ChangesList.Items.Clear();
        if (_session is null)
        {
            ChangesList.Items.Add(Subtle("Open a file to start."));
            return;
        }
        if (_session.AlNlsAddedThisSession)
        {
            ChangesList.Items.Add(new TextBlock { Text = "2-step / no-lift shift code added" });
        }
        if (_session.LoadAxisAddedThisSession)
        {
            ChangesList.Items.Add(new TextBlock { Text = "16-bit ignition load axis added" });
        }
        if (_session.Pressure5120AddedThisSession)
        {
            ChangesList.Items.Add(new TextBlock { Text = "5120 pressure patch added (" + (_session.MapSensor == MapSensor.FourBar ? "4 bar" : "3 bar") + " sensor)" });
        }
        foreach (var (name, cells) in _session.Changes())
        {
            ChangesList.Items.Add(new TextBlock
            {
                Text = $"{name}: {cells} value{(cells == 1 ? "" : "s")} changed",
                TextWrapping = TextWrapping.Wrap,
            });
        }
        var axes = _session.ChangedAxes().Count;
        if (axes > 0)
        {
            ChangesList.Items.Add(new TextBlock { Text = $"{axes} stored ax{(axes == 1 ? "is" : "es")} changed", TextWrapping = TextWrapping.Wrap });
        }
        if (ChangesList.Items.Count == 0)
        {
            ChangesList.Items.Add(Subtle("No changes yet. Use the tools on the left."));
        }
    }

    private TextBlock Subtle(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("SubtleTextBrush") };

    private void AxisBulk_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }
        var window = new AxisBulkWindow(_session) { Owner = this };
        window.ShowDialog();
        AfterPatchChange();
        if (window.Applied.Count > 0)
        {
            LastAction.Text = "Axes: " + string.Join(" ", window.Applied);
        }
    }

    /// <summary>Checks any ECU file's checksums with the built-in ME7Sum and, if they fail, writes a corrected copy.</summary>
    private async void FixChecksums_Click(object sender, RoutedEventArgs e)
    {
        if (Me7Sum() is not { } tool)
        {
            MessageBox.Show(this, "The checksum tool (tools\\me7sum.exe) is missing. Unzip the whole download, keeping the tools folder next to ME7Workshop.exe.",
                "Fix checksums", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var open = new OpenFileDialog
        {
            Title = "Pick the ECU file to check (for example one saved from TunerPro)",
            Filter = "ECU image (*.bin)|*.bin|All files (*.*)|*.*",
        };
        if (open.ShowDialog(this) != true)
        {
            return;
        }
        var input = open.FileName;
        ChecksumResult check;
        ChecksumStatus.Text = "Checking checksums...";
        try
        {
            check = await tool.CheckAsync(input);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, "ME7Sum couldn't run: " + ex.Message, "Fix checksums", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        finally
        {
            UpdateChecksumStatus();
        }
        if (check.Ok)
        {
            MessageBox.Show(this, $"{Path.GetFileName(input)}: all checksums pass. Nothing to fix.", "Checksums OK",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var answer = MessageBox.Show(this,
            $"{Path.GetFileName(input)}: {(check.ErrorsFound > 0 ? $"{check.ErrorsFound} checksum error(s)" : "the checksums don't pass")}.\n\n"
            + "Correct them? You choose where to save the corrected file next (pick the same file to replace it).",
            "Checksums fail", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }
        var save = new SaveFileDialog
        {
            Title = "Save the corrected file",
            Filter = "ECU image (*.bin)|*.bin",
            InitialDirectory = Path.GetDirectoryName(input),
            FileName = Path.GetFileNameWithoutExtension(input) + "-checksummed.bin",
        };
        if (save.ShowDialog(this) != true)
        {
            return;
        }
        ChecksumStatus.Text = "Correcting and verifying checksums...";
        try
        {
            var result = await ChecksumGate.FixFileAsync(tool, input, save.FileName);
            MessageBox.Show(this,
                result.Saved ? $"Saved {result.Path}\n\nChecksums corrected and verified by ME7Sum." : result.Message,
                result.Saved ? "Checksums fixed" : "Not saved", MessageBoxButton.OK, result.Saved ? MessageBoxImage.Information : MessageBoxImage.Error);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, ex.Message, "Not saved", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            UpdateChecksumStatus();
        }
    }

    /// <summary>What to keep in mind when the saved file is opened in TunerPro.</summary>
    private string TunerProNote()
    {
        var note = "Next: open this file in TunerPro with the XDF for this software version and tune it there. "
            + "After saving from TunerPro, use Fix checksums (toolbar) before you flash.";
        if (_session?.Pressure5120Installed == true)
        {
            note += "\n\nThe 5120 patch stores pressures at half resolution. In TunerPro use the \"5120\" entries of your XDF for those maps, "
                + "or they read at half their real value.";
        }
        if (_session?.LoadAxisInstalled == true)
        {
            note += "\n\nKFZW, KFZW2 and KFZWMS now follow the 16-bit load axis. Change that axis with the XDF's 16-bit load axis entry, not the stock 8-bit one.";
        }
        return note;
    }

    private async void OpenStock_Click(object sender, RoutedEventArgs e)
    {
        var binDialog = new OpenFileDialog
        {
            Title = "Open an ECU file (stock read or your own base file)",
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

        await OpenFilesAsync(binDialog.FileName, xdfDialog.FileName);
    }

    /// <summary>Opens a base file with its XDF: warnings and the checksum check, then shows it. False if it wasn't opened.</summary>
    private async Task<bool> OpenFilesAsync(string binPath, string xdfPath)
    {
        TuneSession session;
        try
        {
            session = TuneSession.Open(binPath, XdfParser.Load(xdfPath));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Any problem reading the image or the XDF (bad XML, odd math, missing file) is a "can't open", not a crash.
            MessageBox.Show(this, ex.Message, "Can't open this file", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }

        _settings.LastStockPath = binPath;
        _settings.LastXdfPath = xdfPath;
        _settings.Save();

        if (session.OpenWarnings.Count > 0)
        {
            var go = MessageBox.Show(this,
                "The file opened, but check these before you edit:\n\n- " + string.Join("\n- ", session.OpenWarnings)
                + "\n\nKeep working with this file?",
                "Check this file", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (go != MessageBoxResult.Yes)
            {
                return false;
            }
        }

        _stockChecksumsVerified = false;
        if (Me7Sum() is { } tool)
        {
            ChecksumStatus.Text = "Checking the base file's checksums...";
            try
            {
                var result = await ChecksumGate.VerifyStockAsync(tool, binPath);
                if (!result.Ok)
                {
                    var go = MessageBox.Show(this,
                        "This file's checksums don't pass. That's normal for a file that was edited without correcting them, "
                        + "but it can also mean a bad or partial read.\n\nOpen it anyway? Saving from this app always corrects the checksums.\n\n"
                        + result.Output,
                        "Checksums don't pass", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (go != MessageBoxResult.Yes)
                    {
                        UpdateChecksumStatus();
                        return false;
                    }
                }
                _stockChecksumsVerified = true;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                var go = MessageBox.Show(this,
                    "ME7Sum couldn't check this file: " + ex.Message + "\n\nOpen it anyway? Saving still runs ME7Sum to correct the checksums.",
                    "Checksum check failed", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (go != MessageBoxResult.Yes)
                {
                    UpdateChecksumStatus();
                    return false;
                }
                _stockChecksumsVerified = true;
            }
        }

        _session = session;
        _openedBin = binPath;
        _openedXdf = xdfPath;
        LastAction.Text = "";
        var missing = session.Maps.Count(m => !m.IsAvailable && m.Map.RequiredPatch == PatchKind.None);
        FileStatus.Text = $"{Path.GetFileName(session.StockPath)}  |  {session.Identification}  |  definition {session.Definition.Title}"
            + (missing > 0 ? $"  |  {missing} map(s) not in this definition" : "")
            + (session.DefinitionNotes.Count > 0 ? $"  |  {session.DefinitionNotes.Count} XDF entries corrected (see Help)" : "");
        RefreshFindings();
        UpdateChecksumStatus();
        UpdateToolButtons();
        RefreshChanges();
        if (session.DefinitionNotes.Count > 0 && !string.Equals(_settings.CorrectionsShownFor, xdfPath, StringComparison.OrdinalIgnoreCase))
        {
            _settings.CorrectionsShownFor = xdfPath;
            _settings.Save();
            ShowCorrections(session);
        }
        return true;
    }

    private void Corrections_Click(object sender, RoutedEventArgs e)
    {
        if (_session is not null)
        {
            ShowCorrections(_session);
        }
    }

    private void ShowCorrections(TuneSession session) =>
        MessageBox.Show(this,
            session.DefinitionNotes.Count == 0
                ? "No known mistakes were found in this XDF."
                : "Some entries in this XDF point at the wrong place in the ECU file. The app uses the addresses the ECU code really reads instead. "
                    + "Your XDF file itself isn't changed, so TunerPro still shows the old ones.\n\n- " + string.Join("\n- ", session.DefinitionNotes)
                    + "\n\nIf you edited these maps or their axes before (in TunerPro or build 45 or earlier), check them again. "
                    + "You can reopen this list from the Help menu.",
            "XDF corrections", MessageBoxButton.OK, MessageBoxImage.Information);

    private void SyncDeletes()
    {
        foreach (var (box, delete) in DeleteBoxes())
        {
            var problem = _session is null ? null : HardwareDeletes.Problem(_session, delete);
            box.IsEnabled = _session is not null && problem is null;
            box.IsChecked = _session is not null && problem is null && HardwareDeletes.IsOn(_session, delete);
            if (problem is not null)
            {
                box.ToolTip = "Not available with this definition: " + problem;
            }
        }
    }

    private (CheckBox Box, HardwareDelete Delete)[] DeleteBoxes() =>
        [(EgtDelete, HardwareDelete.EgtSensors), (N249Delete, HardwareDelete.N249)];

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }
        var (box, delete) = DeleteBoxes().First(d => ReferenceEquals(d.Box, sender));
        var on = box.IsChecked == true;
        if (on)
        {
            var text = delete switch
            {
                HardwareDelete.EgtSensors =>
                    "This sets CDATS = 0 and CDATR = 0 (no EGT sensor or EGT regulation fault codes) and CATR = 0 " +
                    "(closed-loop EGT regulation off).\n\nThe ECU's modelled exhaust temperature and its component-protection " +
                    "enrichment are not changed. With the sensors gone, check your logged fueling at high load.\n\nTurn it on?",
                _ =>
                    "This sets N249's two bits in ESKONF (byte 5) to 11. Per the Bosch function sheet (DEKON), 11 means " +
                    "\"diagnosis not active\": no N249 fault code or check-engine light for the removed valve.\n\n" +
                    "Only do this if the valve is really removed or unplugged. Turn it on?",
            };
            if (MessageBox.Show(this, text, HardwareDeletes.DisplayName(delete), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                box.IsChecked = false;
                return;
            }
        }
        HardwareDeletes.Set(_session, delete, on);
        AfterPatchChange();
    }

    private (CheckBox Box, SettingSwitch Switch)[] SwitchBoxes() =>
    [
        (MsrOffBox, SettingSwitch.MsrOff),
        (AsrOffBox, SettingSwitch.AsrOff),
        (ArmdOffBox, SettingSwitch.ArmdOff),
        (SoftLimiterBox, SettingSwitch.SoftLaunchLimiter),
    ];

    private void SyncSwitches()
    {
        foreach (var (box, sw) in SwitchBoxes())
        {
            var problem = _session is null ? null : SettingSwitches.Problem(_session, sw);
            box.IsEnabled = _session is not null && problem is null;
            box.IsChecked = _session is not null && problem is null && SettingSwitches.IsOn(_session, sw);
            if (problem is not null)
            {
                box.ToolTip = "Not available with this definition: " + problem;
            }
        }
    }

    private void Switch_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }
        var (box, sw) = SwitchBoxes().First(d => ReferenceEquals(d.Box, sender));
        var on = box.IsChecked == true;
        SwitchResult result;
        try
        {
            if (on && sw == SettingSwitch.SoftLaunchLimiter)
            {
                var dialog = new SoftLimiterDialog(_session) { Owner = this };
                if (dialog.ShowDialog() != true)
                {
                    box.IsChecked = false;
                    return;
                }
                result = SettingSwitches.SetSoftLaunchLimiter(_session, dialog.LaunchRpm, dialog.RedlineRpm);
            }
            else
            {
                if (on && MessageBox.Show(this, SettingSwitches.Explanation(sw) + "\n\nTurn it on?", SettingSwitches.DisplayName(sw),
                        MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                {
                    box.IsChecked = false;
                    return;
                }
                result = SettingSwitches.Set(_session, sw, on);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            MessageBox.Show(this, ex.Message, SettingSwitches.DisplayName(sw), MessageBoxButton.OK, MessageBoxImage.Warning);
            SyncSwitches();
            return;
        }
        AfterPatchChange();
        LastAction.Text = string.Join(" ", result.Notes);
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void HelpStart_Click(object sender, RoutedEventArgs e) =>
        new HelpWindow("Getting started", MapHelp.GettingStarted) { Owner = this }.Show();

    private void HelpTerms_Click(object sender, RoutedEventArgs e) =>
        new HelpWindow("Map names and terms", MapHelp.NamingGuide) { Owner = this }.Show();

    private void HelpMe7_Click(object sender, RoutedEventArgs e) =>
        new HelpWindow("How ME7 works", MapHelp.HowMe7Works) { Owner = this }.Show();

    private void HelpSheet_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(FunctionSheet.Url) { UseShellExecute = true });

    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.Control)
        {
            return;
        }
        if (e.Key == System.Windows.Input.Key.O)
        {
            e.Handled = true;
            OpenStock_Click(this, new RoutedEventArgs());
        }
        else if (e.Key == System.Windows.Input.Key.S && SaveButton.IsEnabled)
        {
            e.Handled = true;
            Save_Click(this, new RoutedEventArgs());
        }
    }

    /// <summary>Shows the session's sensor and load-axis state in the dropdowns without triggering their handlers.</summary>
    private void SyncPatchCombos()
    {
        RefreshInstalled();
        _syncingCombos = true;
        try
        {
            SensorCombo.IsEnabled = _session is not null;
            LoadAxisCombo.IsEnabled = _session is not null;
            SensorCombo.SelectedIndex = _session is null ? -1 : (int)_session.MapSensor;
            LoadAxisCombo.SelectedIndex = _session is null ? -1 : _session.LoadAxisInstalled ? 1 : 0;
        }
        finally
        {
            _syncingCombos = false;
        }
    }

    private void Sensor_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingCombos || _session is null || SensorCombo.SelectedIndex < 0)
        {
            return;
        }
        var sensor = (MapSensor)SensorCombo.SelectedIndex;
        if (sensor == _session.MapSensor)
        {
            return;
        }
        var adding = sensor != MapSensor.Stock && !_session.Pressure5120Installed;
        if (adding && _session.Pressure5120InstallProblem is { } problem)
        {
            MessageBox.Show(this, problem, "Can't add the 5120 patch", MessageBoxButton.OK, MessageBoxImage.Warning);
            SyncPatchCombos();
            return;
        }
        if (adding)
        {
            var confirm = MessageBox.Show(this,
                "A 3 or 4 bar sensor reads above 2560 hPa, which stock ME7.1 can't store. This adds the \"5120\" patch from your S4wiki definition, plus the pressure limits that list misses:\n\n" +
                "  - 9 code constants change so pressure is stored at half resolution (up to 5120 hPa).\n" +
                $"  - {Pressure5120Patch.Rules.Count} pressure-based values are halved or doubled so they keep the same real value. Maps you see read the same as before.\n" +
                $"  - Entries the definition marks unchanged or unsure are left alone, because no pressure check in the ECU code needs them changed: {string.Join(", ", Pressure5120Patch.LeftAlone)}.\n\n" +
                "The sensor's slope (DSLGRAD) and offset (DSLOFS) are filled in for you:\n" +
                "  3 bar: DSLGRAD 658.82, DSLOFS -63.53.   4 bar: DSLGRAD 875, DSLOFS 62.5.\n" +
                "Overwrite them if your sensor's data sheet says otherwise.\n\n" +
                "This patch hasn't been tested on a running car by this app. Add it?",
                "Add the 5120 patch", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes)
            {
                SyncPatchCombos();
                return;
            }
        }
        else if (sensor == MapSensor.Stock && _session.Pressure5120AddedThisSession)
        {
            var confirm = MessageBox.Show(this,
                "Going back to the stock sensor takes the 5120 patch out. Values you edited in the affected maps (like DSLGRAD, DSLOFS, KFDLULS) are converted back so they keep the same real value. Continue?",
                "Remove the 5120 patch", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes)
            {
                SyncPatchCombos();
                return;
            }
        }
        try
        {
            _session.SetMapSensor(sensor);
        }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(this, ex.Message, "Can't change the MAP sensor", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        string? scaling = null;
        if (_session.MapSensor == sensor && (sensor != MapSensor.Stock || !_session.Pressure5120Installed))
        {
            scaling = MapSensorScaling.Write(_session, sensor);
        }
        AfterPatchChange();
        if (scaling is not null)
        {
            LastAction.Text = scaling;
        }
        if (sensor != MapSensor.Stock)
        {
        }
    }

    private void LoadAxis_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingCombos || _session is null || LoadAxisCombo.SelectedIndex < 0)
        {
            return;
        }
        var want16 = LoadAxisCombo.SelectedIndex == 1;
        if (want16 == _session.LoadAxisInstalled)
        {
            return;
        }
        if (want16)
        {
            if (_session.LoadAxisInstallProblem is { } problem)
            {
                MessageBox.Show(this, problem, "Can't add the 16-bit load axis", MessageBoxButton.OK, MessageBoxImage.Warning);
                SyncPatchCombos();
                return;
            }
            var confirm = MessageBox.Show(this,
                "Stock KFZW, KFZW2 and KFZWMS (latest allowed timing) read load on an 8-bit axis that stops at 191%. This adds the 16-bit load axis patch from your S4wiki definition " +
                "(two instructions at 0x5F49 and a new axis at 0x10030).\n\n" +
                "The new axis starts as a copy of the stock one, so timing doesn't change until you edit \"" + LoadAxisPatch.AxisMapName + "\" (in TunerPro). All three maps then follow that axis.\n\n" +
                "This patch hasn't been tested on a running car by this app. Add it?",
                "Add the 16-bit load axis", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes)
            {
                SyncPatchCombos();
                return;
            }
            _session.InstallLoadAxis();
            AfterPatchChange();
            return;
        }
        if (!_session.LoadAxisAddedThisSession)
        {
            MessageBox.Show(this, "The stock file already has the 16-bit load axis, so it can't be taken out here.", "Load axis", MessageBoxButton.OK, MessageBoxImage.Information);
            SyncPatchCombos();
            return;
        }
        if (MessageBox.Show(this, "Go back to the stock 8-bit axis? Edits to the 16-bit axis are lost; KFZW, KFZW2 and KFZWMS values are kept.", "Load axis",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            SyncPatchCombos();
            return;
        }
        _session.RemoveLoadAxis();
        AfterPatchChange();
    }

    private void CarSetup_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }
        var window = new CarSetupWindow(_session, _carSetup) { Owner = this };
        window.ShowDialog();
        if (window.Current is { } setup)
        {
            _carSetup = setup;
        }
        if (window.Applied.Count == 0)
        {
            return;
        }
        AfterPatchChange();
        LastAction.Text = string.Join(" ", window.Applied);
    }

    private void Maf_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }
        var dialog = new MafScalingDialog(_session) { Owner = this };
        dialog.ShowDialog();
        if (dialog.Changes.Count == 0)
        {
            return;
        }
        AfterPatchChange();
        LastAction.Text = string.Join(" ", dialog.Changes);
    }

    private void Throttle_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }
        var input = new BoreDialog { Owner = this };
        if (input.ShowDialog() != true)
        {
            return;
        }
        try
        {
            var result = ThrottleRescaler.Apply(_session, input.StockBoreMm, input.NewBoreMm);
            AfterPatchChange();
            MessageBox.Show(this,
                $"Rescaled {string.Join(", ", result.ChangedMaps)} for a {input.NewBoreMm:0.#} mm throttle (stock {input.StockBoreMm:0.#} mm). " +
                $"Airflow at each angle is now {result.AreaRatio:0.###} times stock.\n\n" + string.Join("\n\n", result.Notes),
                "Throttle maps rescaled", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            MessageBox.Show(this, ex.Message, "Can't rescale", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Launch_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }
        if (_session.AlNlsAddedThisSession)
        {
            _session.RemoveAlNls();
            AfterPatchChange();
            return;
        }
        if (_session.AlNlsInstallProblem is { } problem)
        {
            MessageBox.Show(this, problem, "Can't add 2-step / no-lift shift", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var confirm = MessageBox.Show(this,
            "This adds setzi62's launch control and no-lift shift code (from the S4wiki guide) to the file:\n\n" +
            "  - 2-step: holds launch rpm while the clutch is down and the car is nearly stopped.\n" +
            "  - No-lift shift: cuts spark briefly when you press the clutch at high rpm with the pedal down.\n\n" +
            "Before you flash it:\n" +
            "  - The guide says it needs the later-style coil driver. Older coil packs can burn, or a fuse can blow.\n" +
            "  - It is hard on the engine, turbos, cats and drivetrain.\n" +
            "  - This code hasn't been tested on a running car by this app. Have boot-mode recovery ready.\n\n" +
            "Add it to the working copy? You can still remove it before saving.",
            "Add 2-step / no-lift shift", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }
        _session.InstallAlNls();
        AfterPatchChange();
    }

    private void Injector_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }
        var current = _session.ReadWorking("KRKTE")[0, 0];
        var dialog = new InjectorDialog(current) { Owner = this };
        if (dialog.ShowDialog() != true)
        {
            return;
        }
        var stored = _session.SetValue("KRKTE", 0, 0, dialog.Krkte);
        AfterPatchChange();
        LastAction.Text = $"KRKTE set to {stored:0.#####} ms/% (was {current:0.#####}).";
    }

    /// <summary>Lists the patches and switches found in the open file (2-step, load axis, 5120, deletes, switches).</summary>
    private void RefreshInstalled()
    {
        if (InstalledPanel is null)
        {
            return;
        }
        InstalledPanel.Children.Clear();
        if (_session is null)
        {
            InstalledPanel.Children.Add(new TextBlock { Text = "Open a file to check.", Foreground = (Brush)FindResource("SubtleTextBrush") });
            return;
        }
        var features = InstalledFeatures.Scan(_session);
        var on = features.Where(f => f.State != FeatureState.Off).ToList();
        if (on.Count == 0)
        {
            InstalledPanel.Children.Add(new TextBlock
            {
                Text = "Nothing installed: no 2-step, load axis or 5120 patch, no deletes or switches.",
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)FindResource("SubtleTextBrush"),
            });
        }
        foreach (var f in on)
        {
            var (mark, color, label) = f.State switch
            {
                FeatureState.InFile => ("✔", Color.FromRgb(0x5C, 0xC8, 0x7A), "in file"),
                FeatureState.AddedNow => ("✚", Color.FromRgb(0x5A, 0xA9, 0xF0), "added now"),
                _ => ("!", Color.FromRgb(0xF0, 0xA0, 0x40), "other version?"),
            };
            InstalledPanel.Children.Add(new TextBlock
            {
                Text = $"{mark} {f.Name}  ({label})",
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(color),
                ToolTip = f.Detail,
                Margin = new Thickness(0, 1, 0, 1),
            });
        }
        var off = features.Where(f => f.State == FeatureState.Off).Select(f => f.Name + ": " + f.Detail);
        InstalledPanel.ToolTip = "Not installed:\n" + string.Join("\n", off);
    }

    private void RefreshFindings()
    {
        Findings.Items.Clear();
        if (_session is null)
        {
            SaveButton.IsEnabled = false;
            FindingsSummary.Text = "Safety checks";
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
            Findings.Items.Add(new TextBlock { Text = _session.Changes().Count == 0 ? "No changes yet." : "No problems found.", Foreground = (Brush)FindResource("SubtleTextBrush") });
        }
        if (_findings.All(f => f.Severity != Severity.Warning))
        {
            AcknowledgeWarnings.IsChecked = false;
        }
        AcknowledgeWarnings.IsEnabled = _findings.Any(f => f.Severity == Severity.Warning);
        var errors = _findings.Count(f => f.Severity == Severity.Error);
        var warnings = _findings.Count - errors;
        FindingsSummary.Text = errors + warnings == 0
            ? "Safety checks: " + (_session.Changes().Count == 0 ? "no changes yet" : "no problems found")
            : $"Safety checks: {(errors > 0 ? $"{errors} blocking save, " : "")}{warnings} warning{(warnings == 1 ? "" : "s")} (click to show)";
        FindingsSummary.Foreground = (Brush)FindResource(errors > 0 ? "ErrorText" : warnings > 0 ? "WarningText" : "SubtleTextBrush");
        UpdateSaveButton();
    }

    private void Acknowledge_Changed(object sender, RoutedEventArgs e) => UpdateSaveButton();

    /// <summary>Everything stopping a save right now, in plain words (empty when the file can be saved).</summary>
    private List<string> SaveBlockers()
    {
        var blockers = new List<string>();
        if (_session is null)
        {
            blockers.Add("Open a file first.");
            return blockers;
        }
        if (Me7Sum() is null)
        {
            blockers.Add("The checksum tool (tools\\me7sum.exe) is missing. Unzip the whole download, keeping the tools folder next to ME7Workshop.exe, or set ME7Sum's location in Settings.");
        }
        if (_session.Changes().Count == 0 && !_session.PatchesAddedThisSession && _session.ChangedAxes().Count == 0)
        {
            blockers.Add("Nothing has changed from the file you opened yet.");
        }
        var errors = _findings.Where(f => f.Severity == Severity.Error).ToList();
        foreach (var error in errors)
        {
            blockers.Add($"Safety check error in {error.Map}: {error.Message}");
        }
        if (errors.Count == 0 && _findings.Count > 0 && AcknowledgeWarnings.IsChecked != true)
        {
            blockers.Add($"There {(_findings.Count == 1 ? "is 1 safety warning" : $"are {_findings.Count} safety warnings")}. Read them under Safety checks, then tick \"I've read the warnings\".");
        }
        return blockers;
    }

    private void UpdateSaveButton()
    {
        // The button stays clickable whenever a file is open, so a click can say what's stopping the save.
        SaveButton.IsEnabled = _session is not null;
        var blockers = SaveBlockers();
        SaveButton.ToolTip = blockers.Count == 0
            ? "Check safety, correct and verify checksums, then save as a new file"
            : "Can't save yet:\n- " + string.Join("\n- ", blockers);
        SaveButton.Opacity = blockers.Count == 0 ? 1 : 0.75;
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }
        // Re-run the checks at the moment of saving.
        RefreshFindings();
        if (SaveBlockers() is { Count: > 0 } blockers)
        {
            FindingsExpander.IsExpanded = _findings.Count > 0;
            MessageBox.Show(this, "The file can't be saved yet:\n\n- " + string.Join("\n\n- ", blockers), "Save base file",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (Me7Sum() is not { } tool)
        {
            return;
        }
        if (!_stockChecksumsVerified)
        {
            // The base file wasn't checked when it opened (for example ME7Sum was missing then): check it now.
            ChecksumResult check;
            try
            {
                check = await ChecksumGate.VerifyStockAsync(tool, _session.StockPath);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                MessageBox.Show(this, "ME7Sum couldn't run: " + ex.Message, "Not saved", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            if (!check.Ok && MessageBox.Show(this,
                    "The file you opened doesn't pass its checksums. Saving corrects them. Continue?\n\n" + check.Output,
                    "Checksums", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                return;
            }
            _stockChecksumsVerified = true;
            UpdateChecksumStatus();
        }

        var stockName = Path.GetFileNameWithoutExtension(_session.StockPath);
        var dialog = new SaveFileDialog
        {
            Title = "Save base file (the file you opened is never overwritten)",
            Filter = "ECU image (*.bin)|*.bin",
            InitialDirectory = Path.GetDirectoryName(_session.StockPath),
            FileName = $"{stockName}-base-{DateTime.Now:yyyyMMdd-HHmm}.bin",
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
                var changes = string.Join("\n", _session.Changes().Select(c => $"  {c.Name}: {c.ChangedCells} cells"));
                if (_session.AlNlsAddedThisSession)
                {
                    changes += "\n  2-step / no-lift shift code added";
                }
                if (_session.LoadAxisAddedThisSession)
                {
                    changes += "\n  16-bit ignition load axis added";
                }
                if (_session.Pressure5120AddedThisSession)
                {
                    changes += "\n  5120 pressure patch added (" + (_session.MapSensor == MapSensor.FourBar ? "4 bar" : "3 bar") + " sensor)";
                }
                MessageBox.Show(this,
                    $"Saved {result.Path}\n\nChecksums corrected and verified by ME7Sum.\n\nChanges:\n{changes}\n\n" + TunerProNote(),
                    "Base file saved", MessageBoxButton.OK, MessageBoxImage.Information);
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

    private Me7SumTool? Me7Sum()
    {
        if (File.Exists(BundledMe7SumPath))
        {
            return new Me7SumTool(BundledMe7SumPath);
        }

        return !string.IsNullOrEmpty(_settings.Me7SumPath) && File.Exists(_settings.Me7SumPath) ? new Me7SumTool(_settings.Me7SumPath) : null;
    }

    private void UpdateChecksumStatus()
    {
        ChecksumStatus.Text = Me7Sum() is null
            ? "Checksum tool missing (tools\\me7sum.exe): saving needs it. Re-extract the whole zip, or set ME7Sum's location."
            : _session is null
                ? (File.Exists(BundledMe7SumPath) ? "Checksums: built-in ME7Sum ready." : "ME7Sum ready.")
                : _stockChecksumsVerified ? "Base file checked." : "Base file checksums are checked when you save.";
    }

    // ME7Sum ships with the app in tools/me7sum.exe (built by CI from nyetwurk/ME7Sum, BSD). A location set by the
    // user is only used when the bundled copy is missing.
    private static string BundledMe7SumPath => Path.Combine(AppContext.BaseDirectory, "tools", "me7sum.exe");
}
