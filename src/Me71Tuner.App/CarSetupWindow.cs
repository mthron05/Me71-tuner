using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Me71Tuner.Core.Tuning;
using Microsoft.Win32;

namespace Me71Tuner.App;

/// <summary>
/// One page for a car's modifications: injectors, MAF, MAP sensor, throttle body, load axis, deletes and switches.
/// Nothing is filled in for you. Save it as a car setup file and apply it to any 8D0907551M file.
/// </summary>
public sealed class CarSetupWindow : Window
{
    private readonly TuneSession _session;
    private readonly TextBox _name = Box(200);
    private readonly TextBox _flow = Box();
    private readonly TextBox _rated = Box();
    private readonly TextBox _fuel = Box();
    private readonly TextBox _multiplier = Box(text: "1");
    private readonly CheckBox _e85 = Check("E85 / ethanol blend (KRKTE x gasoline stoich ÷ blend stoich)");
    private readonly TextBox _ethanol = Box();
    private readonly ComboBox _mafType = Combo("Unchanged", "Hitachi (MLOFS 0)", "Bosch (MLOFS 200 kg/h)");
    private readonly TextBox _mafOffset = Box();
    private readonly TextBox _mafOld = Box();
    private readonly TextBox _mafNew = Box();
    private readonly ComboBox _mapSensor = Combo("Unchanged", "Stock 2.5 bar", "3 bar, Bosch 0 281 002 401 (adds 5120 patch)", "4 bar, Bosch 0 281 006 059 (adds 5120 patch)");
    private readonly TextBox _dslgrad = Box();
    private readonly TextBox _dslofs = Box();
    private readonly TextBox _tbStock = Box();
    private readonly TextBox _tbNew = Box();
    private readonly CheckBox _loadAxis = Check("16-bit ignition load axis (load above 191%)");
    private readonly CheckBox _egt = Check("EGT sensors removed");
    private readonly CheckBox _n249 = Check("N249 diverter valve removed");
    private readonly CheckBox _msr = Check("MSR off");
    private readonly CheckBox _asr = Check("ASR (traction control) off");
    private readonly CheckBox _armd = Check("Anti-judder (ARMD) off at full throttle");
    private readonly TextBox _launch = Box();
    private readonly TextBox _redline = Box();

    /// <summary>What applying the setup changed, for the main window.</summary>
    public List<string> Applied { get; } = [];

    /// <summary>The setup as the page showed it when it closed, for the project file (null if it couldn't be read).</summary>
    public CarSetup? Current { get; private set; }

    public CarSetupWindow(TuneSession session, CarSetup? initial = null)
    {
        _session = session;
        Title = "Car setup";
        Width = 620;
        Height = 760;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(Note("Enter the modifications on the car this file is for. Leave anything you haven't changed empty or on "
            + "\"Unchanged\". Save it as a car setup file to reuse it on another file, then Apply."));
        panel.Children.Add(Row("Setup name", _name));

        panel.Children.Add(Group("Injectors (sets KRKTE)",
            Row("Flow (cc/min)", _flow), Row("Flow rated at (bar)", _rated), Row("Your fuel pressure (bar)", _fuel), Row("Multiplier", _multiplier),
            _e85, Row("Ethanol content % (empty = 85)", _ethanol)));
        panel.Children.Add(Group("MAF",
            Row("Sensor type", _mafType), Row("MLOFS (kg/h, empty = typical)", _mafOffset),
            Row("Old housing inside diameter (mm)", _mafOld), Row("New housing inside diameter (mm)", _mafNew)));
        panel.Children.Add(Group("MAP sensor",
            Row("Sensor", _mapSensor), Row("DSLGRAD", _dslgrad), Row("DSLOFS", _dslofs),
            Note("Picking 3 or 4 bar fills in DSLGRAD/DSLOFS (3 bar 658.82 / -63.53, 4 bar 875 / 62.5). Change them if your sensor differs.")));
        _mapSensor.SelectionChanged += (_, _) =>
        {
            var sensor = _mapSensor.SelectedIndex switch { 2 => MapSensor.ThreeBar, 3 => MapSensor.FourBar, _ => (MapSensor?)null };
            if (sensor is { } picked && MapSensorScaling.For(picked) is { } values)
            {
                _dslgrad.Text = values.Dslgrad.ToString(CultureInfo.InvariantCulture);
                _dslofs.Text = values.Dslofs.ToString(CultureInfo.InvariantCulture);
            }
            else if (_mapSensor.SelectedIndex is 0 or 1)
            {
                _dslgrad.Text = "";
                _dslofs.Text = "";
            }
        };
        panel.Children.Add(Group("Throttle body",
            Row($"Stock bore (mm, B5 S4 usually {ThrottleRescaler.TypicalStockBoreMm:0})", _tbStock), Row("New bore (mm)", _tbNew)));
        panel.Children.Add(Group("Patches, deletes and switches",
            _loadAxis, _egt, _n249, _msr, _asr, _armd,
            Row("Soft launch limiter rpm (NMAX)", _launch), Row("Redline (NMAXOG)", _redline)));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(Button("Load setup…", Load_Click));
        buttons.Children.Add(Button("Save setup…", Save_Click));
        var apply = Button("Apply to this file", Apply_Click);
        apply.IsDefault = true;
        buttons.Children.Add(apply);
        var close = Button("Close", (_, _) => Close());
        close.IsCancel = true;
        buttons.Children.Add(close);
        panel.Children.Add(buttons);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        // Typing a new bore starts the stock bore at the usual B5 S4 size; it can be changed.
        _tbNew.TextChanged += (_, _) =>
        {
            if (_tbNew.Text.Trim().Length > 0 && _tbStock.Text.Trim().Length == 0)
            {
                _tbStock.Text = ThrottleRescaler.TypicalStockBoreMm.ToString("0", CultureInfo.CurrentCulture);
            }
        };

        if (initial is not null)
        {
            Show(initial);
        }
        Closing += (_, _) =>
        {
            try
            {
                Current = Read();
            }
            catch (ArgumentException)
            {
                Current = null;
            }
        };

        // Show what the file already has for the on/off items.
        _loadAxis.IsChecked = session.LoadAxisInstalled;
        _egt.IsChecked = HardwareDeletes.IsOn(session, HardwareDelete.EgtSensors);
        _n249.IsChecked = HardwareDeletes.IsOn(session, HardwareDelete.N249);
        _msr.IsChecked = SettingSwitches.IsOn(session, SettingSwitch.MsrOff);
        _asr.IsChecked = SettingSwitches.IsOn(session, SettingSwitch.AsrOff);
        _armd.IsChecked = SettingSwitches.IsOn(session, SettingSwitch.ArmdOff);
    }

    private CarSetup Read() => new()
    {
        Name = _name.Text.Trim(),
        InjectorFlowCcMin = Num(_flow),
        InjectorRatedBar = Num(_rated),
        FuelPressureBar = Num(_fuel),
        InjectorMultiplier = Num(_multiplier) ?? 1,
        E85 = _e85.IsChecked == true,
        EthanolPercent = Num(_ethanol),
        MafSensor = _mafType.SelectedIndex switch { 1 => MafSensorType.Hitachi, 2 => MafSensorType.Bosch, _ => null },
        MafOffset = Num(_mafOffset),
        MafOldDiameterMm = Num(_mafOld),
        MafNewDiameterMm = Num(_mafNew),
        MapSensor = _mapSensor.SelectedIndex switch { 1 => MapSensor.Stock, 2 => MapSensor.ThreeBar, 3 => MapSensor.FourBar, _ => null },
        Dslgrad = Num(_dslgrad),
        Dslofs = Num(_dslofs),
        ThrottleStockMm = Num(_tbStock),
        ThrottleNewMm = Num(_tbNew),
        LoadAxis16Bit = _loadAxis.IsChecked == true,
        EgtSensorsRemoved = _egt.IsChecked == true,
        N249Removed = _n249.IsChecked == true,
        MsrOff = _msr.IsChecked == true,
        AsrOff = _asr.IsChecked == true,
        ArmdOff = _armd.IsChecked == true,
        LaunchLimiterRpm = Num(_launch),
        RedlineRpm = Num(_redline),
    };

    private void Show(CarSetup s)
    {
        _name.Text = s.Name;
        Set(_flow, s.InjectorFlowCcMin);
        Set(_rated, s.InjectorRatedBar);
        Set(_fuel, s.FuelPressureBar);
        Set(_multiplier, s.InjectorMultiplier);
        _e85.IsChecked = s.E85;
        Set(_ethanol, s.EthanolPercent);
        _mafType.SelectedIndex = s.MafSensor switch { MafSensorType.Hitachi => 1, MafSensorType.Bosch => 2, _ => 0 };
        Set(_mafOffset, s.MafOffset);
        Set(_mafOld, s.MafOldDiameterMm);
        Set(_mafNew, s.MafNewDiameterMm);
        _mapSensor.SelectedIndex = s.MapSensor switch { MapSensor.Stock => 1, MapSensor.ThreeBar => 2, MapSensor.FourBar => 3, _ => 0 };
        Set(_dslgrad, s.Dslgrad);
        Set(_dslofs, s.Dslofs);
        Set(_tbStock, s.ThrottleStockMm);
        Set(_tbNew, s.ThrottleNewMm);
        _loadAxis.IsChecked = s.LoadAxis16Bit;
        _egt.IsChecked = s.EgtSensorsRemoved;
        _n249.IsChecked = s.N249Removed;
        _msr.IsChecked = s.MsrOff;
        _asr.IsChecked = s.AsrOff;
        _armd.IsChecked = s.ArmdOff;
        Set(_launch, s.LaunchLimiterRpm);
        Set(_redline, s.RedlineRpm);
    }

    private void Load_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Car setup (*.carsetup.json)|*.carsetup.json|JSON|*.json|All files|*.*" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        try
        {
            Show(CarSetup.Load(dialog.FileName));
        }
        catch (Exception ex)
        {
            Warn("Couldn't read that setup: " + ex.Message);
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        CarSetup setup;
        try
        {
            setup = Read();
        }
        catch (ArgumentException ex)
        {
            Warn(ex.Message);
            return;
        }
        var dialog = new SaveFileDialog
        {
            Filter = "Car setup (*.carsetup.json)|*.carsetup.json",
            FileName = (setup.Name.Length > 0 ? setup.Name : "my car") + ".carsetup.json",
        };
        if (dialog.ShowDialog(this) == true)
        {
            setup.Save(dialog.FileName);
        }
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var setup = Read();
            if (setup.Validate() is { Count: > 0 } problems)
            {
                Warn(string.Join("\n", problems));
                return;
            }
            if (MessageBox.Show(this,
                    "Apply this setup to the open file? Rescaled maps (MAF, throttle) are rebuilt from stock, and each on/off item "
                    + "is set as shown. Every change is an ordinary map edit you can see, revert or save in a profile.",
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }
            Applied.AddRange(CarSetupApplier.Apply(_session, setup));
            MessageBox.Show(this, string.Join("\n", Applied), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Warn(ex.Message);
        }
    }

    private static double? Num(TextBox box)
    {
        if (string.IsNullOrWhiteSpace(box.Text))
        {
            return null;
        }
        return double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? v
            : throw new ArgumentException($"\"{box.Text}\" isn't a number.");
    }

    private static void Set(TextBox box, double? value) =>
        box.Text = value?.ToString("0.####", CultureInfo.InvariantCulture) ?? "";

    private void Warn(string text) => MessageBox.Show(this, text, Title, MessageBoxButton.OK, MessageBoxImage.Warning);

    private static TextBox Box(double width = 90, string text = "") => new() { Width = width, Text = text, HorizontalAlignment = HorizontalAlignment.Left };

    private static ComboBox Combo(params string[] items) => new() { Width = 220, ItemsSource = items, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Left };

    private static CheckBox Check(string text) => new() { Content = text, Margin = new Thickness(0, 2, 0, 2) };

    private static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };

    private static DockPanel Row(string label, FrameworkElement input)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        row.Children.Add(new TextBlock { Text = label, Width = 230, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(input);
        return row;
    }

    private static GroupBox Group(string header, params UIElement[] children)
    {
        var stack = new StackPanel();
        foreach (var c in children)
        {
            stack.Children.Add(c);
        }
        return new GroupBox { Header = header, Content = stack, Padding = new Thickness(6), Margin = new Thickness(0, 0, 0, 8) };
    }

    private static Button Button(string text, RoutedEventHandler click)
    {
        var b = new Button { Content = text, Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(8, 0, 0, 0) };
        b.Click += click;
        return b;
    }
}
