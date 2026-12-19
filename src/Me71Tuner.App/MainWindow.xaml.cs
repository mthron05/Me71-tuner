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
    private bool _syncingCombos;

    public MainWindow()
    {
        InitializeComponent();
        UpdateChecksumStatus();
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

        CloseProject();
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
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or System.Xml.XmlException)
        {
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
        _history = null;
        _selectedMap = null;
        _lastSavedPath = null;
        var missing = session.Maps.Count(m => !m.IsAvailable && m.Map.RequiredPatch == PatchKind.None);
        FileStatus.Text = $"{Path.GetFileName(session.StockPath)}  |  {session.Identification}  |  definition {session.Definition.Title}"
            + (missing > 0 ? $"  |  {missing} map(s) not in this definition (grey in the list)" : "");
        BuildTree();
        ShowMap(null);
        RefreshFindings();
        UpdateChecksumStatus();
        UpdateToolButtons();
        ResetEditingState();
        return true;
    }

    private void UpdateToolButtons()
    {
        ThrottleButton.IsEnabled = _session is not null && ThrottleRescaler.Maps.All(m => _session.Get(m).IsAvailable);
        LaunchButton.IsEnabled = _session is not null;
        FlexButton.IsEnabled = _session is not null;
        InjectorButton.IsEnabled = _session?.Get("KRKTE").IsAvailable == true;
        MafButton.IsEnabled = _session is not null && MafScaling.Problem(_session) is null;
        CarSetupButton.IsEnabled = _session is not null;
        SaveProfileButton.IsEnabled = _session is not null;
        LoadProfileButton.IsEnabled = _session is not null;
        CompareProfileButton.IsEnabled = _session is not null;
        LogsButton.IsEnabled = _session is not null;
        PidButton.IsEnabled = _session is not null;
        LaunchButton.Content = _session?.AlNlsAddedThisSession == true ? "Remove 2-step / no-lift shift" : "Install 2-step / no-lift shift...";
        FlexButton.Content = _session?.FlexFuelAddedThisSession == true ? "Remove flex fuel patch" : "Install flex fuel (stage 1)...";
        SyncPatchCombos();
        SyncDeletes();
        SyncSwitches();
    }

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
        ShowMap(_selectedMap);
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
        ShowMap(_selectedMap);
        LinkedInfo.Text = string.Join(" ", result.Notes);
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void HelpStart_Click(object sender, RoutedEventArgs e) =>
        new HelpWindow("Getting started", MapHelp.GettingStarted) { Owner = this }.Show();

    private void HelpTerms_Click(object sender, RoutedEventArgs e) =>
        new HelpWindow("Map names and terms", MapHelp.NamingGuide) { Owner = this }.Show();

    private void HelpMe7_Click(object sender, RoutedEventArgs e) =>
        new HelpWindow("How ME7 works", MapHelp.HowMe7Works) { Owner = this }.Show();

    private void HelpSheets_Click(object sender, RoutedEventArgs e) =>
        new HelpWindow("Bosch function sheets",
            $"Map descriptions, functions and change impacts come from two Bosch function sheets:\n\n"
            + $"1. {FunctionSheet.Source} (English, hosted by S4wiki). Help > Open the Bosch ME7 function sheet opens it.\n"
            + $"2. {FunctionSheet.Source18T}. Used first for boost control (LDRPID, LDRLMX, LDTVMA, LDOB), the pressure sensors "
            + "(GGDSAS), EGT control (ATR) and the other turbo functions the Alfa sheet doesn't have. Its descriptions of maps in your "
            + "XDF were translated to English; other German text is shown with a rough word-by-word translation.\n\n"
            + "How they differ from your 8D0907551M:\n" + FunctionSheet.Differences18T
            + "\n\nPage numbers say which sheet they refer to.") { Owner = this }.Show();

    private void HelpSheet_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(FunctionSheet.Url) { UseShellExecute = true });

    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.Control)
        {
            return;
        }
        if (HandleEditKeys(e))
        {
            e.Handled = true;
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

    private void MapSearch_Changed(object sender, RoutedEventArgs e) => ApplyMapFilter();

    /// <summary>Hides maps whose name, description and group don't contain the search text; empty groups are hidden too.</summary>
    private void ApplyMapFilter()
    {
        var query = MapSearch.Text.Trim();
        foreach (TreeViewItem group in MapTree.Items)
        {
            FilterItem(group, query, "");
        }
    }

    /// <summary>Returns whether the item (or anything under it) matches; hides it otherwise.</summary>
    private bool FilterItem(TreeViewItem item, string query, string parentPath)
    {
        if (item.Tag is string name)
        {
            var map = _session?.Get(name);
            if (CoreOnlyBox.IsChecked == true && map is { Map.IsExtra: true })
            {
                item.Visibility = Visibility.Collapsed;
                return false;
            }
            var visible = query.Length == 0 || map is null
                || map.Map.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || map.Map.Purpose.Contains(query, StringComparison.OrdinalIgnoreCase)
                || map.Map.ChangeWhen.Contains(query, StringComparison.OrdinalIgnoreCase)
                || parentPath.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (map.Map.IsExtra && MapHelp.RoughTranslation(map.Map.FixedTable!.Description) is { } english
                    && english.Contains(query, StringComparison.OrdinalIgnoreCase))
                || (FunctionSheet.Find(map.Map.TitleInDefinition) is { } sheet
                    && (sheet.Description.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || (sheet.FunctionTitle?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)));
            item.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            return visible;
        }

        var path = parentPath + " " + (item.Header as string ?? "");
        var anyVisible = false;
        foreach (TreeViewItem child in item.Items)
        {
            anyVisible |= FilterItem(child, query, path);
        }
        item.Visibility = anyVisible ? Visibility.Visible : Visibility.Collapsed;
        if ((query.Length > 0 || CoreOnlyBox.IsChecked == true) && anyVisible)
        {
            item.IsExpanded = true;
        }
        return anyVisible;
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
                "A 3 or 4 bar sensor reads above 2560 hPa, which stock ME7.1 can't store. This adds the \"5120\" patch from your S4wiki definition:\n\n" +
                "  - 9 code constants change so pressure is stored at half resolution (up to 5120 hPa).\n" +
                $"  - {Pressure5120Patch.Rules.Count} pressure-based values are halved or doubled so they keep the same real value. Maps you see read the same as before.\n" +
                $"  - Entries the definition marks unchanged or unsure are left alone: {string.Join(", ", Pressure5120Patch.LeftAlone)}.\n\n" +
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
            LinkedInfo.Text = scaling;
        }
        if (sensor != MapSensor.Stock)
        {
            ShowMap("DSLGRAD");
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
                "Stock KFZW and KFZW2 read load on an 8-bit axis that stops at 191%. This adds the 16-bit load axis patch from your S4wiki definition " +
                "(two instructions at 0x5F49 and a new axis at 0x10030).\n\n" +
                "The new axis starts as a copy of the stock one, so timing doesn't change until you edit \"" + LoadAxisPatch.AxisMapName + "\" under Timing.\n\n" +
                "This patch hasn't been tested on a running car by this app. Add it?",
                "Add the 16-bit load axis", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes)
            {
                SyncPatchCombos();
                return;
            }
            _session.InstallLoadAxis();
            AfterPatchChange();
            ShowMap(LoadAxisPatch.AxisMapName);
            return;
        }
        if (!_session.LoadAxisAddedThisSession)
        {
            MessageBox.Show(this, "The stock file already has the 16-bit load axis, so it can't be taken out here.", "Load axis", MessageBoxButton.OK, MessageBoxImage.Information);
            SyncPatchCombos();
            return;
        }
        if (MessageBox.Show(this, "Go back to the stock 8-bit axis? Edits to the 16-bit axis are lost; KFZW and KFZW2 values are kept.", "Load axis",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            SyncPatchCombos();
            return;
        }
        _session.RemoveLoadAxis();
        AfterPatchChange();
        ShowMap("KFZW");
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
            MarkProjectDirty();
        }
        if (window.Applied.Count == 0)
        {
            return;
        }
        AfterPatchChange();
        ShowMap(_selectedMap);
        LinkedInfo.Text = string.Join(" ", window.Applied);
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
        BuildTree();
        ShowMap("MLHFM");
        OnMapEdited();
        LinkedInfo.Text = string.Join(" ", dialog.Changes);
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
            BuildTree();
            ShowMap("KFMSNWDK");
            RefreshFindings();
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
        ShowMap("LaunchRPM");
    }

    private void Flex_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }
        if (_session.FlexFuelAddedThisSession)
        {
            _session.RemoveFlexFuel();
            AfterPatchChange();
            return;
        }
        if (_session.FlexFuelInstalled)
        {
            ShowMap(FlexFuelPatch.E0FrequencyName);
            return;
        }
        if (_session.FlexFuelInstallProblem is { } problem)
        {
            MessageBox.Show(this, problem, "Can't add flex fuel", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var confirm = MessageBox.Show(this,
            "This adds new ECU code (stage 1 of flex fuel) to the file:\n\n" +
            "  - Reads an ethanol content sensor's frequency signal wired to an EGT sensor input\n" +
            "    (bank 1 by default; set FLEX_BANK to 2 for the bank 2 input).\n" +
            "    Use the sensor's own frequency output (50-150 Hz). A 0-5 V signal won't work on this input.\n" +
            "  - Works out ethanol % for logging (flexeth_w). Fuel, timing and boost are NOT changed yet.\n" +
            "  - That bank's exhaust temperature comes from the ECU's EGT model instead of the sensor.\n" +
            "  - EGT sensor diagnosis (CDATS) is turned off so no fault is stored.\n\n" +
            "Before you flash it:\n" +
            "  - This code is new and hasn't run in a car yet. Have boot-mode recovery ready.\n" +
            "  - Log flexeth_w and flexhz_w with fuel of known ethanol content and check them.\n\n" +
            "Add it to the working copy? You can still remove it before saving.",
            "Add flex fuel (stage 1)", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }
        _session.InstallFlexFuel();
        AfterPatchChange();
        ShowMap(FlexFuelPatch.E0FrequencyName);
    }

    private void FlexLogging_Click(object sender, RoutedEventArgs e)
    {
        var open = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Pick the .ecu file ME7Info made for your ECU",
            Filter = "ME7Logger ECU file (*.ecu)|*.ecu|All files (*.*)|*.*",
        };
        if (open.ShowDialog(this) != true)
        {
            return;
        }
        try
        {
            var (lines, added) = FlexFuelPatch.AddLoggerLines(File.ReadAllLines(open.FileName));
            if (added == 0)
            {
                MessageBox.Show(this, "The flex fuel values are already in this file.", "Flex fuel logging", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            File.Copy(open.FileName, open.FileName + ".bak", overwrite: true);
            File.WriteAllLines(open.FileName, lines);
            MessageBox.Show(this,
                $"Added {added} values to {Path.GetFileName(open.FileName)} (a copy of the old file is next to it as .bak).\n\n" +
                "Add these names to your log config: " + string.Join(", ", FlexFuelPatch.LoggerVariableNames) + ".\n" +
                "tccpats_w works even without the patch: sensor Hz = 312500 / tccpats_w.",
                "Flex fuel logging", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "Flex fuel logging", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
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
        ShowMap("KRKTE");
        OnMapEdited();
        LinkedInfo.Text = $"KRKTE set to {stored:0.#####} ms/% (was {current:0.#####}).";
    }

    private string ProfilesFolder()
    {
        var folder = Path.Combine(Path.GetDirectoryName(_session!.StockPath) ?? ".", "ME7 Workshop profiles");
        Directory.CreateDirectory(folder);
        return folder;
    }

    private void SaveProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }
        var dialog = new SaveFileDialog
        {
            Title = "Save profile (for example 91 or E85)",
            Filter = "Tune profile (*.me71profile.json)|*.me71profile.json",
            InitialDirectory = ProfilesFolder(),
            FileName = "91.me71profile.json",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        var name = Path.GetFileName(dialog.FileName).Replace(".me71profile.json", "", StringComparison.OrdinalIgnoreCase);
        var profile = TuneProfile.Capture(_session, name);
        profile.Save(dialog.FileName);
        MessageBox.Show(this, $"Saved profile \"{name}\" with {profile.Maps.Count} changed maps{(profile.LaunchPatch ? ", the 2-step / no-lift shift patch" : "")}{(profile.LoadAxisPatch ? ", the 16-bit load axis" : "")}{(profile.MapSensor != MapSensor.Stock ? ", the 5120 patch for a " + (profile.MapSensor == MapSensor.FourBar ? "4" : "3") + " bar sensor" : "")}.",
            "Profile saved", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private TuneProfile? PickProfile(string title)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = "Tune profile (*.me71profile.json)|*.me71profile.json", InitialDirectory = ProfilesFolder() };
        if (dialog.ShowDialog(this) != true)
        {
            return null;
        }
        try
        {
            return TuneProfile.Load(dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            MessageBox.Show(this, ex.Message, "Can't read profile", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
    }

    private void LoadProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || PickProfile("Load profile") is not { } profile)
        {
            return;
        }
        if (_session.Changes().Count > 0 || _session.PatchesAddedThisSession)
        {
            if (MessageBox.Show(this, "Loading a profile replaces all your current edits. Continue?", "Load profile",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                return;
            }
        }
        try
        {
            var warnings = profile.ApplyTo(_session);
            AfterPatchChange();
            ShowMap(_selectedMap);
            MessageBox.Show(this, $"Loaded \"{profile.Name}\" ({profile.Maps.Count} maps).{(warnings.Count > 0 ? "\n\n" + string.Join("\n", warnings) : "")}",
                "Profile loaded", MessageBoxButton.OK, warnings.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(this, ex.Message, "Can't load profile", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CompareProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || PickProfile("Compare with profile") is not { } profile)
        {
            return;
        }
        var differences = profile.CompareWith(_session);
        var text = differences.Count == 0
            ? $"Your current edits match \"{profile.Name}\" exactly."
            : $"Maps that differ from \"{profile.Name}\":\n\n" + string.Join("\n", differences.Select(d => $"  {d.Map}: {d.DifferentCells} cells"));
        if (profile.LaunchPatch != _session.AlNlsAddedThisSession)
        {
            text += $"\n\n2-step / no-lift shift patch: {(profile.LaunchPatch ? "in the profile" : "not in the profile")}, {(_session.AlNlsAddedThisSession ? "added now" : "not added now")}.";
        }
        if (profile.LoadAxisPatch != _session.LoadAxisAddedThisSession)
        {
            text += $"\n\n16-bit load axis: {(profile.LoadAxisPatch ? "in the profile" : "not in the profile")}, {(_session.LoadAxisAddedThisSession ? "added now" : "not added now")}.";
        }
        if (profile.MapSensor != _session.MapSensor)
        {
            text += $"\n\nMAP sensor: {profile.MapSensor} in the profile, {_session.MapSensor} now.";
        }
        MessageBox.Show(this, text, "Compare with profile", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Pid_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }
        new PidHelperWindow(_session, null, () =>
        {
            AfterPatchChange();
            ShowMap(_selectedMap);
        })
        { Owner = this }.ShowDialog();
    }

    private void Logs_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }
        // One cable, one logger: the live view has to let go of the port first.
        StopLive(quiet: true);
        var window = new LogWindow(_session, _settings, () =>
        {
            AfterPatchChange();
            ShowMap(_selectedMap);
        }, _logPaths)
        { Owner = this };
        window.ShowDialog();
        _logPaths = [.. window.LogPaths];
        MarkProjectDirty();
    }

    private void AfterPatchChange()
    {
        RecordHistory();
        BuildTree();
        RefreshFindings();
        UpdateToolButtons();
        MarkProjectDirty();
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

    private void BuildTree()
    {
        MapTree.Items.Clear();
        if (_session is null)
        {
            return;
        }
        foreach (var group in _session.Maps.GroupBy(m => m.Map.Group).OrderBy(g => g.Key))
        {
            var coreCount = group.Count(m => !m.Map.IsExtra);
            var groupItem = new TreeViewItem
            {
                Header = EssentialMaps.DisplayName(group.Key),
                IsExpanded = group.Key != MapGroup.AllMaps && coreCount > 0,
                FontWeight = FontWeights.SemiBold,
                ToolTip = group.Key == MapGroup.AllMaps
                    ? "XDF entries that don't belong to a tuning area, sorted by their categories. Change these only when you know what they do."
                    : $"{group.Count()} maps, {coreCount} core tuning maps (★ first)",
            };
            if (group.Key == MapGroup.AllMaps)
            {
                foreach (var category in group.GroupBy(m => MapHelp.CategoryDisplayName(m.Map.Category ?? "Uncategorized")).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
                {
                    var categoryItem = new TreeViewItem { Header = category.Key, IsExpanded = false, FontWeight = FontWeights.Normal };
                    foreach (var map in category.OrderBy(m => m.Map.IsExtra).ThenBy(m => m.Map.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        categoryItem.Items.Add(MapItem(map));
                    }
                    groupItem.Items.Add(categoryItem);
                }
            }
            else
            {
                // Core maps keep their curated order, then every other XDF map of the same area by name.
                foreach (var map in group.Where(m => !m.Map.IsExtra))
                {
                    groupItem.Items.Add(MapItem(map));
                }
                foreach (var map in group.Where(m => m.Map.IsExtra).OrderBy(m => m.Map.Name, StringComparer.OrdinalIgnoreCase))
                {
                    groupItem.Items.Add(MapItem(map));
                }
            }
            MapTree.Items.Add(groupItem);
        }
        RefreshTreeLabels();
        ApplyMapFilter();
    }

    private TreeViewItem MapItem(ResolvedMap map) => new()
    {
        Header = TreeLabel(map),
        Tag = map.Map.Name,
        FontWeight = FontWeights.Normal,
        Foreground = (Brush)FindResource(!map.IsAvailable ? "DisabledTextBrush" : map.Map.IsExtra ? "TextBrush" : "AccentBrush"),
        ToolTip = !map.IsAvailable
            ? map.Problem
            : map.Map.IsExtra
                ? map.Map.Purpose + (FunctionSheet.Find(map.Map.TitleInDefinition) is { } sheet ? $"\nBosch: {sheet.Description}" : "")
                : $"{map.Map.Purpose}. Change when: {map.Map.ChangeWhen}.",
    };

    /// <summary>Map entries (items with a map name in Tag) under a tree item, at any depth.</summary>
    private static IEnumerable<TreeViewItem> MapItems(ItemsControl parent)
    {
        foreach (TreeViewItem item in parent.Items)
        {
            if (item.Tag is string)
            {
                yield return item;
            }
            else
            {
                foreach (var child in MapItems(item))
                {
                    yield return child;
                }
            }
        }
    }

    private string TreeLabel(ResolvedMap map)
    {
        // Core tuning maps carry a star; other XDF maps get matching padding so names line up.
        var name = (map.Map.IsExtra ? "    " : "★ ") + map.Map.Name;
        if (!map.IsAvailable)
        {
            return $"{name}  (unavailable)";
        }
        var changed = _session!.ChangedCellCount(map.Map.Name);
        return changed > 0 ? $"{name}  ({changed} changed)" : name;
    }

    private void RefreshTreeLabels()
    {
        if (_session is null)
        {
            return;
        }
        foreach (var item in MapItems(MapTree))
        {
            var map = _session.Get((string)item.Tag);
            item.Header = TreeLabel(map);
            item.FontWeight = map.IsAvailable && _session.ChangedCellCount(map.Map.Name) > 0 ? FontWeights.SemiBold : FontWeights.Normal;
        }
        // Categories with edits inside show it, so changes in collapsed groups aren't hidden.
        foreach (TreeViewItem group in MapTree.Items)
        {
            foreach (var category in group.Items.OfType<TreeViewItem>().Where(i => i.Tag is null))
            {
                var anyChanged = MapItems(category).Any(i => i.FontWeight == FontWeights.SemiBold);
                category.FontWeight = anyChanged ? FontWeights.SemiBold : FontWeights.Normal;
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
        if (name != _selectedMap)
        {
            LinkedInfo.Text = "";
        }
        _selectedMap = name;
        UpdateEditCommands();
        MapGrid.Columns.Clear();
        MapGrid.ItemsSource = null;
        RevertButton.IsEnabled = false;
        ScaleButton.IsEnabled = false;
        AxisButton.IsEnabled = false;
        ImpactExpander.Visibility = Visibility.Collapsed;

        Graph.Clear();
        if (_session is null || name is null)
        {
            MapTitle.Text = _session is null ? "Open a file to start" : "Pick a map on the left";
            MapDescription.Text = "";
            MapAxes.Text = "";
            return;
        }

        var resolved = _session.Get(name);
        MapTitle.Text = name;
        MapDescription.Text = resolved.Map.IsExtra
            ? $"From your XDF ({MapHelp.CategoryDisplayName(resolved.Map.Category ?? "")}). Not on the core tuning list: change it only when you know what it does."
            : $"{resolved.Map.Purpose}. Change when: {resolved.Map.ChangeWhen}.";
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
        if (MapHelp.RoughTranslation(table.Description) is { } english)
        {
            MapAxes.Text += $"\nRough English: {english}";
        }
        MapAxes.Text += $"\nAddress 0x{table.Data.Address:X}, {table.Data.ElementSizeBits}-bit, {table.Rows} x {table.Columns}.";
        if (FunctionSheet.Find(table.Title) is { } sheet)
        {
            MapAxes.Text += $"\nBosch function sheet: {sheet.Description}."
                + (sheet.Function is null ? "" : $" Function {sheet.Function}{(sheet.FunctionTitle is null ? "" : $" ({sheet.FunctionTitle})")}, {sheet.PageText}.")
                + (sheet.Sheet == SheetSource.Audi18T ? " (1.8T turbo sheet: background only, details can differ on the 2.7T.)" : " (ME7.3.1 sheet: background only, details can differ on the 2.7T.)");
        }

        if (ChangeImpact.Describe(table.Title) is { } impact)
        {
            ImpactInfo.Text = (MapHelp.StructureNote(table.Title) is { } note ? note + "\n\n" : "") + impact + "\n\nFrom the Bosch function sheets (Alfa 2.0 and 1.8T turbo): a guide to what to watch, details can differ on the 2.7T.";
            ImpactExpander.Visibility = Visibility.Visible;
        }
        AxisButton.IsEnabled = AxisEditor.Axis(_session, name, true) is not null || AxisEditor.Axis(_session, name, false) is not null;
        var axisUsers = AxisEditor.Users(_session, table.Data);
        if (axisUsers.Count > 0)
        {
            MapAxes.Text += $"\nThis is an axis used by {string.Join(", ", axisUsers.Select(u => u.Map).Distinct())}. Changing it re-interpolates those maps.";
        }

        var session = _session;
        var compareValues = ActiveCompare?.Read(session, name);
        var viewOnly = compareValues is not null && _compareView != CompareView.Edit;
        var display = working;
        if (viewOnly)
        {
            display = new double[table.Rows, table.Columns];
            for (var r = 0; r < table.Rows; r++)
            {
                for (var c = 0; c < table.Columns; c++)
                {
                    display[r, c] = _compareView == CompareView.Difference ? working[r, c] - compareValues![r, c] : compareValues![r, c];
                }
            }
        }
        var heatValues = (viewOnly ? display.Cast<double>() : working.Cast<double>().Concat(stock.Cast<double>())).Where(v => !double.IsNaN(v)).ToList();
        var heatMin = heatValues.Count > 0 ? heatValues.Min() : 0;
        var heatMax = heatValues.Count > 0 ? heatValues.Max() : 1;
        var heatOn = HeatColors.IsChecked == true && table.Rows * table.Columns > 1;
        var diverging = viewOnly && _compareView == CompareView.Difference;
        Brush? Heat(double v)
        {
            if (diverging)
            {
                // Difference view: red where your file is higher, blue where it's lower, nothing where equal.
                var span = Math.Max(Math.Abs(heatMin), Math.Abs(heatMax));
                if (Math.Abs(v) < 1e-9 || span < 1e-12)
                {
                    return null;
                }
                var strength = (byte)(40 + (110 * Math.Min(1, Math.Abs(v) / span)));
                var d = new SolidColorBrush(v > 0 ? Color.FromArgb(strength, 0xE0, 0x4B, 0x3A) : Color.FromArgb(strength, 0x2B, 0x5C, 0xD6));
                d.Freeze();
                return d;
            }
            if (!heatOn)
            {
                return null;
            }
            var t = heatMax - heatMin < 1e-12 ? 0.5 : (v - heatMin) / (heatMax - heatMin);
            var brush = new SolidColorBrush(ChartColors.Heat(t, 70));
            brush.Freeze();
            return brush;
        }
        _gridTransposed = transpose;
        MapGrid.IsReadOnly = viewOnly;
        Graph.Show(name, (double[,])working.Clone(), stock, x, y, Unit(table.Units), Unit(xUnits), Unit(yUnits));
        Graph.PointDragged = viewOnly ? null : (r, c, v) => GraphPointDragged(name, r, c, v);
        ShowGraphExtras(name, table, compareValues);
        if (compareValues is not null)
        {
            MapTitle.Text = name + (viewOnly
                ? (_compareView == CompareView.Difference ? $"   (yours minus {ActiveCompare!.Name}, read-only)" : $"   ({ActiveCompare!.Name}, read-only)")
                : $"   (comparing with {ActiveCompare!.Name})");
        }
        var trace = TraceFor(name);
        MapCell Cell(int r, int c) => viewOnly
            ? new(display[r, c], display[r, c], _ => display[r, c], Heat) { At = (r, c) }
            : CellFor(r, c);
        MapCell CellFor(int r, int c) => new(working[r, c], stock[r, c], v =>
        {
            _pendingEdit = $"{name} cell";
            var old = session.ReadWorking(name)[r, c];
            if (axisUsers.Count > 0)
            {
                // An axis listed as its own entry: change it through the axis path so every map using it follows.
                try
                {
                    var result = AxisEditor.SetAxisTableCell(session, table, table.Rows == 1 ? c : r, v, reinterpolate: true);
                    if (result is not null)
                    {
                        LinkedInfo.Text = $"Axis shared by {string.Join(", ", result.Users.Select(u => u.Map).Distinct())}"
                            + (result.Reinterpolated.Count > 0 ? $"; re-interpolated {string.Join(", ", result.Reinterpolated)}" : "")
                            + (result.Notes.Count > 0 ? ". " + string.Join(" ", result.Notes) : "");
                        RefreshTreeLabels();
                        return result.Values[table.Rows == 1 ? c : r];
                    }
                }
                catch (ArgumentException ex)
                {
                    MessageBox.Show(this, ex.Message, "Axis not changed", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return old;
                }
            }
            var stored = session.SetValue(name, r, c, v);
            ApplyLinked(name, [(r, c, stored - old)]);
            return stored;
        }, Heat, trace is null ? null : TraceText(trace, r, c)) { At = (r, c) };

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
        ScaleButton.IsEnabled = true;
    }

    private Style ChangedCellStyle(int column)
    {
        var style = new Style(typeof(DataGridCell), (Style)FindResource(typeof(DataGridCell)));
        style.Setters.Add(new Setter(ToolTipProperty, new Binding($"Cells[{column}].ToolTip")));
        style.Setters.Add(new Setter(BackgroundProperty, new Binding($"Cells[{column}].Heat")));
        var trigger = new DataTrigger { Binding = new Binding($"Cells[{column}].IsChanged"), Value = true };
        trigger.Setters.Add(new Setter(BorderBrushProperty, FindResource("ChangedCellText")));
        trigger.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(1)));
        trigger.Setters.Add(new Setter(FontWeightProperty, FontWeights.Bold));
        trigger.Setters.Add(new Setter(ForegroundProperty, FindResource("ChangedCellText")));
        var traced = new DataTrigger { Binding = new Binding($"Cells[{column}].HasTrace"), Value = true };
        traced.Setters.Add(new Setter(BorderBrushProperty, FindResource("AccentBrush")));
        traced.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(0, 0, 0, 2)));
        style.Triggers.Add(traced);
        style.Triggers.Add(trigger);
        // Live view: the cell the engine is on now, and the neighbors it's blending with.
        var liveGreen = new SolidColorBrush(Color.FromRgb(0x3D, 0xF5, 0x8A));
        var near = new DataTrigger { Binding = new Binding($"Cells[{column}].Live"), Value = 1 };
        near.Setters.Add(new Setter(BorderBrushProperty, liveGreen));
        near.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(2)));
        style.Triggers.Add(near);
        var on = new DataTrigger { Binding = new Binding($"Cells[{column}].Live"), Value = 2 };
        on.Setters.Add(new Setter(BackgroundProperty, liveGreen));
        on.Setters.Add(new Setter(ForegroundProperty, Brushes.Black));
        on.Setters.Add(new Setter(FontWeightProperty, FontWeights.Bold));
        on.Setters.Add(new Setter(BorderBrushProperty, Brushes.White));
        on.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(2)));
        style.Triggers.Add(on);
        return style;
    }

    private void ApplyLinked(string editedMap, IReadOnlyList<(int Row, int Col, double Delta)> deltas)
    {
        if (_session is null || AutoLinked.IsChecked != true && MirrorCams.IsChecked != true)
        {
            return;
        }
        IReadOnlyList<LinkedUpdate> updates;
        if (AutoLinked.IsChecked == true)
        {
            updates = LinkedMaps.Apply(_session, editedMap, deltas, MirrorCams.IsChecked == true);
        }
        else
        {
            // Mirroring only.
            updates = LinkedMaps.MirrorPairs.Any(p => p.A == editedMap || p.B == editedMap)
                ? LinkedMaps.Apply(_session, editedMap, deltas, mirrorCamStates: true).Where(u => LinkedMaps.MirrorPairs.Any(p => p.A == u.Map || p.B == u.Map)).ToList()
                : [];
        }
        LinkedInfo.Text = updates.Count == 0 ? "" : "Linked: " + string.Join("; ", updates.Select(u => $"{u.Map} {u.Reason}"));
    }

    private void OnMapEdited()
    {
        RefreshInstalled();
        RecordHistory();
        RefreshGraph();
        RefreshTreeLabels();
        RefreshFindings();
        SyncDeletes();
        SyncSwitches();
        MarkProjectDirty();
    }

    private void Scale_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || _selectedMap is null)
        {
            return;
        }
        var dialog = new ScaleDialog(_selectedMap) { Owner = this };
        if (dialog.ShowDialog() != true)
        {
            return;
        }
        var factor = 1 + (dialog.Percent / 100);
        if (_selectedMap == MafScaling.Curve)
        {
            // MLHFM: scale the real airflow (MLHFM - MLOFS), not the raw curve.
            try
            {
                LinkedInfo.Text = string.Join(" ", MafScaling.Scale(_session, factor).Notes);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                MessageBox.Show(this, ex.Message, "Scale map", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            ShowMap(_selectedMap);
            OnMapEdited();
            return;
        }
        var before = _session.ReadWorking(_selectedMap);
        var deltas = new List<(int Row, int Col, double Delta)>();
        var clipped = 0;
        for (var r = 0; r < before.GetLength(0); r++)
        {
            for (var c = 0; c < before.GetLength(1); c++)
            {
                try
                {
                    var stored = _session.SetValue(_selectedMap, r, c, before[r, c] * factor);
                    deltas.Add((r, c, stored - before[r, c]));
                }
                catch (ArgumentOutOfRangeException)
                {
                    clipped++;
                }
            }
        }
        ApplyLinked(_selectedMap, deltas);
        ShowMap(_selectedMap);
        OnMapEdited();
        if (clipped > 0)
        {
            MessageBox.Show(this, $"{clipped} cells couldn't take the new value (out of the storable range) and were left as they were.",
                "Scale map", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Axis_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || _selectedMap is null)
        {
            return;
        }
        var dialog = new AxisDialog(_session, _selectedMap) { Owner = this };
        if (dialog.ShowDialog() != true)
        {
            return;
        }
        ShowMap(_selectedMap);
        LinkedInfo.Text = dialog.Summary;
        OnMapEdited();
    }

    private void ImpactReport_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }
        new HelpWindow("Change impact report", ChangeImpact.Report(_session)) { Owner = this }.Show();
    }

    private void Revert_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || _selectedMap is null)
        {
            return;
        }
        _session.RevertToStock(_selectedMap);
        // Inverse partners go back to stock together, so they stay a matching pair.
        foreach (var partner in new[] { ("KFMIRL", "KFMIOP"), ("KFMSNWDK", "KFWDKMSN") }
                     .Where(p => p.Item1 == _selectedMap || p.Item2 == _selectedMap)
                     .Select(p => p.Item1 == _selectedMap ? p.Item2 : p.Item1)
                     .Where(p => _session.Get(p).IsAvailable))
        {
            _session.RevertToStock(partner);
            LinkedInfo.Text = $"Linked: {partner} also reverted to stock";
        }
        ShowMap(_selectedMap);
        OnMapEdited();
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
            blockers.Add("Nothing has changed from the file you opened yet. (A cell you're still typing in is stored when you press Enter or click another cell.)");
        }
        var errors = _findings.Where(f => f.Severity == Severity.Error).ToList();
        foreach (var error in errors)
        {
            blockers.Add($"Safety check error in {error.Map}: {error.Message}");
        }
        if (errors.Count == 0 && _findings.Count > 0 && AcknowledgeWarnings.IsChecked != true)
        {
            blockers.Add($"There {(_findings.Count == 1 ? "is 1 safety warning" : $"are {_findings.Count} safety warnings")}. Read them under Safety checks, then tick \"I've read the warnings and will check logs\".");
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
        // Commit a cell that's still being typed in, then re-run the checks at the moment of saving.
        MapGrid.CommitEdit(DataGridEditingUnit.Row, exitEditingMode: true);
        RefreshFindings();
        if (SaveBlockers() is { Count: > 0 } blockers)
        {
            FindingsExpander.IsExpanded = _findings.Count > 0;
            MessageBox.Show(this, "The file can't be saved yet:\n\n- " + string.Join("\n\n- ", blockers), "Save tuned file",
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
            var check = await ChecksumGate.VerifyStockAsync(tool, _session.StockPath);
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
                MarkProjectDirty();
                var changes = string.Join("\n", _session.Changes().Select(c => $"  {c.Name}: {c.ChangedCells} cells"));
                if (_session.AlNlsAddedThisSession)
                {
                    changes += "\n  2-step / no-lift shift code added";
                }
                if (_session.LoadAxisAddedThisSession)
                {
                    changes += "\n  16-bit ignition load axis added";
                }
                if (_session.FlexFuelAddedThisSession)
                {
                    changes += "\n  Flex fuel stage 1 code added";
                }
                if (_session.Pressure5120AddedThisSession)
                {
                    changes += "\n  5120 pressure patch added (" + (_session.MapSensor == MapSensor.FourBar ? "4 bar" : "3 bar") + " sensor)";
                }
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

    private void Flash_Click(object sender, RoutedEventArgs e)
    {
        var window = new FlashWindow(_settings, _lastSavedPath, () => Me7Sum()) { Owner = this };
        window.ShowDialog();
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

    // ME7Sum ships with the app in tools/me7sum.exe (built by CI from nyetwurk/ME7Sum, BSD). A location set by the
    // user is only used when the bundled copy is missing.
    private static string BundledMe7SumPath => Path.Combine(AppContext.BaseDirectory, "tools", "me7sum.exe");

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

    private static string Axis(IReadOnlyList<double> axis, int index) =>
        index < axis.Count ? axis[index].ToString("0.##", CultureInfo.CurrentCulture) : index.ToString(CultureInfo.CurrentCulture);

    private static string Unit(string units) => string.IsNullOrWhiteSpace(units) || units == "-" ? "no unit" : units;
}
